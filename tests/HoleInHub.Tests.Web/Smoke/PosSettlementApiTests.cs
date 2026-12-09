using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using HoleInHub.Business.Reservations;
using HoleInHub.Business.Services;
using HoleInHub.Data.Context;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Data.Reservations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

[Trait("Category", "Integration")]
public sealed class PosSettlementApiTests
{
    [Fact]
    public async Task DepositScopeConfirmsCurrentHoldsAndRecordsLateEvidenceOnce()
    {
        var database = "test_pos_deposit_" + Guid.NewGuid().ToString("N");
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                    ["MongoDb:DatabaseName"] = database,
                    ["ReservationPolicy:ReservationDepositsEnabled"] = "true",
                    ["ReservationPolicy:StaffDepositReceiptsEnabled"] = "true",
                    ["ReservationPolicy:ReviewEnd"] = "1.00:00:00",
                    ["ReservationPolicy:ReviewDays:0"] = "0",
                    ["ReservationPolicy:ReviewDays:1"] = "1",
                    ["ReservationPolicy:ReviewDays:2"] = "2",
                    ["ReservationPolicy:ReviewDays:3"] = "3",
                    ["ReservationPolicy:ReviewDays:4"] = "4",
                    ["ReservationPolicy:ReviewDays:5"] = "5",
                    ["ReservationPolicy:ReviewDays:6"] = "6"
                })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
        var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
        var now = DateTime.UtcNow;
        const string endpoint = "/api/v1/reservations/RES-DEPOSIT/deposit";
        var evidence = new { paymentReference = "pay-1", eventId = "event-1", amount = 5000m, currency = "PHP", verifiedAt = now, status = "paid" };
        async Task UseKey(params string[] permissions)
        {
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            client.DefaultRequestHeaders.Add("X-Api-Key", await access.IssueAsync("POS", 30, permissions, default));
        }
        try
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            await UseKey(IntegrationAccess.WriteSettlements);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            await UseKey("deposits.write");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);

            await new Migration_002_Reservations().UpAsync(context.Database, default);
            await new AccountsMigration().UpAsync(context.Database, default);
            await new Migration_004_BookingProcess().UpAsync(context.Database, default);
            await new Migration_005_GoogleAccounts().UpAsync(context.Database, default);
            await new Migration_006_SchemaHardening().UpAsync(context.Database, default);
            var migration = new Migration_035_PosDeposits();
            await migration.UpAsync(context.Database, default);
            await migration.UpAsync(context.Database, default);
            await new Migration_036_ReservationDeposits().UpAsync(context.Database, default);
            await context.Migrations.InsertOneAsync(new() { MigrationId = migration.MigrationId, Checksum = migration.CalculateChecksum() });
            var receiptMigration = new Migration_037_StaffDepositReceipts();
            await receiptMigration.UpAsync(context.Database, default);
            await receiptMigration.UpAsync(context.Database, default);
            await context.Migrations.InsertOneAsync(new() { MigrationId = receiptMigration.MigrationId, Checksum = receiptMigration.CalculateChecksum() });
            var refundMigration = new Migration_038_CancellationRefunds();
            await refundMigration.UpAsync(context.Database, default);
            await refundMigration.UpAsync(context.Database, default);
            var records = context.Database.GetCollection<ReservationRecord>("reservations");
            ReservationRecord Booking(string reference, DateTime start, DateTime deadline) => new()
            {
                Reference = reference,
                AccountId = "customer",
                Email = "deposit@example.test",
                Service = "WholeShop",
                Status = "Pending",
                PolicyVersion = 1,
                DepositAmount = 5000m,
                PaymentStatus = "AwaitingDeposit",
                CreatedUtc = now.AddHours(-1),
                StartUtc = start,
                EndUtc = start.AddHours(1),
                ReviewDeadlineUtc = deadline,
                ResourceIds = ["bay-2"],
                Attendees = 2,
                IdempotencyKey = reference,
                SubmissionHash = "test"
            };
            var current = Booking("RES-DEPOSIT", now.AddDays(1), now.AddMinutes(30));
            current.RentalTotal = 10000m;
            var overdue = Booking("RES-DEPOSIT-LATE", now.AddDays(2), now.AddMinutes(-1));
            var regular = Booking("HIH-REGULAR", now.AddDays(3), now.AddHours(-1));
            regular.Service = "Regular";
            regular.DepositDeadlineUtc = now.AddMinutes(30);
            var preview = Booking("HIH-PREVIEW", now.AddDays(4), now.AddMinutes(30));
            preview.Status = "Confirmed";
            preview.PaymentStatus = "DepositReceived";
            var noDeposit = Booking("HIH-NO-DEPOSIT", now.AddDays(5), now.AddMinutes(30));
            noDeposit.Service = "Regular";
            noDeposit.DepositAmount = null;
            noDeposit.PaymentStatus = "NotRequired";
            await records.InsertManyAsync([current, overdue, regular, preview, noDeposit]);
            await UseKey(IntegrationAccess.WriteDeposits, IntegrationAccess.ReadReservations);
            async Task<JsonElement> Billing(string id) =>
                (await client.GetFromJsonAsync<JsonElement>($"/api/v1/reservations/{id}")).GetProperty("billing");
            var before = await Billing(current.Id);
            Assert.Equal("PHP", before.GetProperty("currency").GetString());
            Assert.Equal(10000m, before.GetProperty("reservationTotal").GetDecimal());
            Assert.Equal(5000m, before.GetProperty("depositRequired").GetDecimal());
            Assert.Equal(0m, before.GetProperty("depositCollected").GetDecimal());
            var previewBilling = await Billing(preview.Id);
            Assert.Equal(0m, previewBilling.GetProperty("depositCollected").GetDecimal());
            Assert.Equal("Unverified", previewBilling.GetProperty("depositStatus").GetString());
            var noDepositBilling = await Billing(noDeposit.Id);
            Assert.Equal(0m, noDepositBilling.GetProperty("depositRequired").GetDecimal());
            Assert.Equal(JsonValueKind.Null, noDepositBilling.GetProperty("reservationTotal").ValueKind);
            const string regularEndpoint = "/api/v1/reservations/HIH-REGULAR/deposit";
            var due = await client.GetFromJsonAsync<JsonElement>(regularEndpoint);
            Assert.Equal(regular.Id, due.GetProperty("id").GetString());
            Assert.Equal(5000m, due.GetProperty("amount").GetDecimal());
            var held = evidence with { status = "held", eventId = "event-regular", paymentReference = "pay-regular" };
            var paid = await client.PutAsJsonAsync(regularEndpoint, held);
            paid.EnsureSuccessStatusCode();
            Assert.Equal("confirmed", (await paid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            var settled = await records.Find(x => x.Id == regular.Id).SingleAsync();
            Assert.Equal("Confirmed", settled.Status);
            Assert.Equal("DepositReceived", settled.PaymentStatus);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(regularEndpoint)).StatusCode);

            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(endpoint, evidence with { currency = "USD" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(endpoint, evidence with { amount = 4999m })).StatusCode);
            var posDeposit = new
            {
                reference = current.Reference,
                reservationId = current.Id,
                evidence.eventId,
                status = "held",
                evidence.amount,
                method = "GCash",
                evidence.paymentReference,
                evidence.verifiedAt
            };
            var confirmed = await client.PutAsJsonAsync(endpoint, posDeposit);
            confirmed.EnsureSuccessStatusCode();
            Assert.Equal("confirmed", (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(endpoint, posDeposit)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            var lateEndpoint = "/api/v1/reservations/RES-DEPOSIT-LATE/deposit";
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(lateEndpoint, evidence)).StatusCode);
            var late = await client.PutAsJsonAsync(lateEndpoint, evidence with { eventId = "event-2", paymentReference = "pay-2" });
            late.EnsureSuccessStatusCode();
            Assert.Equal("requires_reconciliation", (await late.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            var stored = await records.Find(x => x.Id == current.Id).SingleAsync();
            Assert.Equal("Confirmed", stored.Status);
            Assert.Equal("DepositReceived", stored.PaymentStatus);
            Assert.Equal("pay-1", stored.PosDeposit?.PaymentReference);
            Assert.Null(stored.FinalSettlement);
            Assert.Single(stored.History, entry => entry.EventType == "PosDepositVerified");
            var collected = await Billing(current.Id);
            Assert.Equal(5000m, collected.GetProperty("depositCollected").GetDecimal());
            Assert.Equal(0m, collected.GetProperty("depositRefunded").GetDecimal());
            var lateStored = await records.Find(x => x.Id == overdue.Id).SingleAsync();
            Assert.Equal("Expired", lateStored.Status);
            Assert.Equal("LatePayment", lateStored.PaymentStatus);
            var refund = evidence with { status = "refunded", eventId = "refund-2", paymentReference = "pay-2" };
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(lateEndpoint, refund)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(lateEndpoint, refund)).StatusCode);
            var refunded = await records.Find(x => x.Id == overdue.Id).SingleAsync();
            Assert.Equal("Refunded", refunded.PaymentStatus);
            Assert.Single(refunded.History, entry => entry.EventType == "PosDepositRefunded");
            var refundedBilling = await Billing(overdue.Id);
            Assert.Equal(5000m, refundedBilling.GetProperty("depositCollected").GetDecimal());
            Assert.Equal(5000m, refundedBilling.GetProperty("depositRefunded").GetDecimal());

            var staffBooking = Booking("HIH-STAFF-RECEIPT", now.AddDays(6), now.AddMinutes(30));
            staffBooking.Service = "Regular";
            staffBooking.FirstName = "Guest";
            staffBooking.LastName = "Player";
            staffBooking.Phone = "09123456789";
            staffBooking.AccountId = "guest:deposit";
            staffBooking.DepositDeadlineUtc = now.AddMinutes(30);
            var token = new string('A', 64);
            staffBooking.AccessTokenHash = GuestBookingService.Hash(token);
            await records.InsertOneAsync(staffBooking);
            var reservations = scope.ServiceProvider.GetRequiredService<ReservationService>();
            var pos = new DepositDelivery();
            var staffEndpoint = $"/staff/reservations/{staffBooking.Id}/staff-deposit";
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(staffEndpoint, null)).StatusCode);
            Assert.Equal(StaffDepositDelivery.Conflict, await reservations.RecordStaffDepositAsync(
                staffBooking.Id, 4999m, "GCash", "receipt-1", "manager-1", pos, default));
            Assert.Empty(pos.Submissions);
            Assert.Equal(StaffDepositDelivery.Pending, await reservations.RecordStaffDepositAsync(
                staffBooking.Id, 5000m, "GCash", "receipt-1", "manager-1", pos, default));
            var staffSaved = await records.Find(x => x.Id == staffBooking.Id).SingleAsync();
            Assert.Equal("Confirmed", staffSaved.Status);
            Assert.Equal("manager-1", staffSaved.PosDeposit?.StaffReceipt?.StaffId);
            Assert.Null(staffSaved.PosDeposit?.StaffReceipt?.SentUtc);
            Assert.Equal(5000m, (await Billing(staffBooking.Id)).GetProperty("depositCollected").GetDecimal());

            await records.UpdateOneAsync(x => x.Id == staffBooking.Id,
                Builders<ReservationRecord>.Update.Set(x => x.Phone, "09987654321"));
            Assert.Equal(StaffDepositDelivery.Sent, await reservations.SendStaffDepositAsync(staffBooking.Id, pos, default));
            Assert.Equal(StaffDepositDelivery.Sent, await reservations.RecordStaffDepositAsync(
                staffBooking.Id, 5000m, "GCash", "receipt-1", "manager-2", pos, default));
            Assert.Equal(StaffDepositDelivery.Conflict, await reservations.RecordStaffDepositAsync(
                staffBooking.Id, 5000m, "Cash", "receipt-1", "manager-2", pos, default));
            Assert.Equal(new PosDepositSubmission(staffBooking.Id, "Guest Player", "09123456789", 5000m, "GCash", "receipt-1"),
                pos.Submissions[0]);
            Assert.Equal(2, pos.Submissions.Count);
            Assert.Equal(pos.Submissions[0], pos.Submissions[1]);
            staffSaved = await records.Find(x => x.Id == staffBooking.Id).SingleAsync();
            Assert.NotNull(staffSaved.PosDeposit?.StaffReceipt?.SentUtc);
            Assert.Single(staffSaved.History, item => item.EventType == "StaffDepositRecorded");

            var statusUrl = $"/Reservations/Status/{staffBooking.Id}?token={token}";
            var status = await client.GetStringAsync(statusUrl);
            Assert.Contains("Deposit received", status);
            var csrf = WebUtility.HtmlDecode(Regex.Match(status, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            var cancelled = await client.PostAsync($"/Reservations/RequestCancellation/{staffBooking.Id}",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = csrf, ["token"] = token }));
            Assert.Equal(HttpStatusCode.Redirect, cancelled.StatusCode);
            status = await client.GetStringAsync(statusUrl);
            Assert.Contains("Cancelled", status);
            Assert.Contains("Refund pending", status);
            Assert.DoesNotContain("Deposit refunded", status);
            Assert.Equal("RefundPending", (await Billing(staffBooking.Id)).GetProperty("depositStatus").GetString());

            var cancellationDelivery = new CancellationDelivery();
            Assert.False(await reservations.DeliverNextPosCancellationAsync(cancellationDelivery, default));
            Assert.False(await reservations.DeliverNextPosCancellationAsync(cancellationDelivery, default));
            var notice = Assert.Single(cancellationDelivery.Notices);
            Assert.Equal(staffBooking.Id, notice.ExternalId);
            Assert.Equal(staffBooking.Reference, notice.Reference);
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/staff/reservations/{staffBooking.Id}/staff-refund", null)).StatusCode);
            Assert.Equal(PosDepositResult.Conflict, await reservations.RecordStaffRefundAsync(staffBooking.Id, 4500m, "returned-1", "manager-1", default));
            Assert.Equal(PosDepositResult.Refunded, await reservations.RecordStaffRefundAsync(staffBooking.Id, 5000m, "returned-1", "manager-1", default));
            Assert.Equal(PosDepositResult.Refunded, await reservations.RecordStaffRefundAsync(staffBooking.Id, 5000m, "returned-1", "manager-2", default));
            Assert.Equal(PosDepositResult.Conflict, await reservations.RecordStaffRefundAsync(staffBooking.Id, 5000m, "returned-2", "manager-2", default));
            var customerView = await client.GetStringAsync(statusUrl);
            Assert.Contains("Cancelled", customerView);
            Assert.Contains("Deposit refunded", customerView);
            Assert.Contains("Amount refunded", customerView);
            var transactions = await reservations.GetOwnedTransactionsAsync(staffBooking.AccountId, default);
            var original = Assert.Single(transactions);
            Assert.Equal("receipt-1", original.PaymentReference);
            Assert.Equal(5000m, original.VerifiedPosRefundAmount);
            var refundSaved = await records.Find(row => row.Id == staffBooking.Id).SingleAsync();
            Assert.Equal("manager-1", refundSaved.PosDepositRefund?.KeyId);
            Assert.Single(refundSaved.History, row => row.EventType == "StaffDepositRefunded");
            Assert.NotNull(refundSaved.PosCancellation?.NextAttemptUtc);
            await records.UpdateOneAsync(row => row.Id == staffBooking.Id,
                Builders<ReservationRecord>.Update.Set(row => row.PosCancellation!.NextAttemptUtc, now));
            Assert.True(await reservations.DeliverNextPosCancellationAsync(cancellationDelivery, default));
            Assert.Equal(notice, cancellationDelivery.Notices[1]);
            Assert.False(await reservations.DeliverNextPosCancellationAsync(cancellationDelivery, default));
            Assert.Equal(5000m, (await Billing(staffBooking.Id)).GetProperty("depositRefunded").GetDecimal());

            await records.UpdateOneAsync(row => row.Id == regular.Id, Builders<ReservationRecord>.Update.Set(row => row.Status, "No-show"));
            Assert.Equal(PosDepositResult.Conflict, await reservations.RecordStaffRefundAsync(regular.Id, 5000m, "returned-no-show", "manager-1", default));
            var noShowRefund = refund with { eventId = "refund-no-show", paymentReference = "pay-regular", verifiedAt = DateTime.UtcNow };
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(regularEndpoint, noShowRefund)).StatusCode);
            Assert.Equal("DepositRetained", (await Billing(regular.Id)).GetProperty("depositStatus").GetString());

            var store = scope.ServiceProvider.GetRequiredService<ReservationPersistence>();
            var cutoff = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).UtcDateTime;
            var exactHour = Booking("HIH-EXACT-HOUR", cutoff.AddHours(1), cutoff.AddMinutes(5));
            exactHour.Service = "Regular";
            var lateCancellation = Booking("HIH-LATE-CANCELLATION", cutoff.AddMinutes(59), cutoff.AddMinutes(5));
            lateCancellation.Service = "Regular";
            await records.InsertManyAsync([exactHour, lateCancellation]);
            Assert.True(await store.TransitionAsync(exactHour.Id, "request-cancellation", "Customer", cutoff, [], default));
            Assert.False(await store.TransitionAsync(lateCancellation.Id, "request-cancellation", "Customer", cutoff, [], default));
            Assert.True(await store.TransitionAsync(lateCancellation.Id, "staff-cancel", "manager-1", cutoff, [], default, "Customer called"));
            Assert.True(await store.TransitionAsync(current.Id, "request-cancellation", "Customer", cutoff, [], default));
            var requested = await records.Find(row => row.Id == current.Id).SingleAsync();
            Assert.Equal("Confirmed", requested.Status);
            Assert.Null(requested.PosCancellation);
            Assert.Equal("DepositReceived", (await Billing(current.Id)).GetProperty("depositStatus").GetString());
            Assert.True(await store.TransitionAsync(current.Id, "cancel", "manager-1", cutoff, [], default));
            Assert.NotNull((await records.Find(row => row.Id == current.Id).SingleAsync()).PosCancellation);
            Assert.Equal("RefundPending", (await Billing(current.Id)).GetProperty("depositStatus").GetString());
            Assert.Equal(PosDepositResult.Conflict, await reservations.RecordStaffRefundAsync(exactHour.Id, 5000m, "unpaid", "manager-1", default));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    private sealed class CancellationDelivery : IPosCancellationClient
    {
        public List<PosCancellationNotice> Notices { get; } = [];

        public Task<bool> ReportAsync(PosCancellationNotice cancellation, CancellationToken ct)
        {
            Notices.Add(cancellation);
            return Task.FromResult(Notices.Count > 1);
        }
    }

    private sealed class DepositDelivery : IPosDepositClient
    {
        public List<PosDepositSubmission> Submissions { get; } = [];

        public Task<bool> ReportAsync(PosDepositSubmission deposit, CancellationToken ct)
        {
            Submissions.Add(deposit);
            return Task.FromResult(Submissions.Count > 1);
        }
    }

    [Fact]
    public async Task OnlySettlementKeyCanRecordFullPaymentAndVisitStaysCheckedIn()
    {
        var database = "test_pos_settlement_" + Guid.NewGuid().ToString("N");
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                    ["MongoDb:DatabaseName"] = database,
                    ["ReservationPolicy:RequirePosSettlement"] = "true"
                })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
            var records = context.Database.GetCollection<ReservationRecord>("reservations");
            var now = DateTime.UtcNow;
            var booking = new ReservationRecord { ReservationId = "RES-POS-API", Status = "Checked-In", CreatedUtc = now.AddHours(-1) };
            await records.InsertOneAsync(booking);
            using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
            var endpoint = "/api/v1/reservations/" + booking.Id + "/final-settlement";
            var evidence = new { billReference = "bill-1", eventId = "event-1", verifiedAt = now, status = "fully_settled" };

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            client.DefaultRequestHeaders.Add("X-Api-Key", await access.IssueAsync("Ordering", 30, [IntegrationAccess.AuthenticateOrdering], default));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            var posKey = await access.IssueAsync("POS", 30, [IntegrationAccess.WriteSettlements], default);
            client.DefaultRequestHeaders.Add("X-Api-Key", posKey);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(endpoint, evidence with { status = "partial" })).StatusCode);
            var recorded = await client.PutAsJsonAsync(endpoint, evidence);
            Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
            var correlationId = Assert.Single(recorded.Headers.GetValues("X-Correlation-ID"));
            var request = Assert.Single((await access.LogsAsync(null, 1, default)).Items, row => row.Id == correlationId);
            Assert.Equal("POS", request.KeyName);
            Assert.Equal("PUT /api/v1/reservations/{id}/final-settlement", request.Route);
            Assert.Equal(200, request.Status);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/reservations/{booking.Reference}/final-settlement", evidence)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(endpoint, evidence with { billReference = "bill-2" })).StatusCode);

            var stored = await records.Find(x => x.Id == booking.Id).SingleAsync();
            Assert.Equal("Checked-In", stored.Status);
            Assert.Null(stored.CheckedOutUtc);
            Assert.Equal("event-1", stored.FinalSettlement?.EventId);
            Assert.Equal(booking.Reference, stored.FinalSettlement?.ReservationId);
            Assert.Equal(1, stored.Revision);

            var keyId = posKey[..32];
            for (var index = 0; index < 21; index++)
            {
                await access.LogAsync(new($"trace-{index:D2}", keyId, "GET /example", 404, now.AddDays(1), 1), default);
            }
            await access.DeleteAsync(keyId, default);
            var firstPage = await access.LogsAsync(keyId, 1, default);
            var secondPage = await access.LogsAsync(keyId, 2, default);
            Assert.Equal(20, firstPage.Items.Length);
            Assert.True(firstPage.HasMore);
            Assert.False(secondPage.HasMore);
            Assert.Equal(keyId, secondPage.Key);
            Assert.Equal("trace-20", firstPage.Items[0].Id);
            Assert.Equal("trace-00", secondPage.Items[0].Id);
            Assert.All(secondPage.Items, row => Assert.Equal("POS", row.KeyName));
            Assert.Empty(firstPage.Items.Select(row => row.Id).Intersect(secondPage.Items.Select(row => row.Id)));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
}
