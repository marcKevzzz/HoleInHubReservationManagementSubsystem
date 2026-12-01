using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
                    ["MongoDb:DatabaseName"] = database
                })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
        var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
        var now = DateTime.UtcNow;
        const string endpoint = "/api/v1/reservations/RES-DEPOSIT/deposit";
        var evidence = new { paymentReference = "pay-1", eventId = "event-1", amount = 5000m, currency = "PHP", verifiedAt = now, status = "paid" };
        async Task UseKey(string permission)
        {
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            client.DefaultRequestHeaders.Add("X-Api-Key", await access.IssueAsync("POS", 30, [permission], default));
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
            await context.Migrations.InsertOneAsync(new() { MigrationId = migration.MigrationId, Checksum = migration.CalculateChecksum() });
            var records = context.Database.GetCollection<ReservationRecord>("reservations");
            ReservationRecord Booking(string reference, DateTime start, DateTime deadline) => new()
            {
                Reference = reference, AccountId = "customer", Email = "deposit@example.test", Service = "WholeShop",
                Status = "Pending", PolicyVersion = 1, DepositAmount = 5000m, PaymentStatus = "AwaitingDeposit",
                CreatedUtc = now.AddHours(-1), StartUtc = start, EndUtc = start.AddHours(1), ReviewDeadlineUtc = deadline,
                ResourceIds = ["bay-2"], Attendees = 2, IdempotencyKey = reference, SubmissionHash = "test"
            };
            var current = Booking("RES-DEPOSIT", now.AddDays(1), now.AddMinutes(30));
            var overdue = Booking("RES-DEPOSIT-LATE", now.AddDays(2), now.AddMinutes(-1));
            await records.InsertManyAsync([current, overdue]);

            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(endpoint, evidence with { currency = "USD" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(endpoint, evidence with { amount = 4999m })).StatusCode);
            var confirmed = await client.PutAsJsonAsync(endpoint, evidence);
            confirmed.EnsureSuccessStatusCode();
            Assert.Equal("confirmed", (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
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
            var lateStored = await records.Find(x => x.Id == overdue.Id).SingleAsync();
            Assert.Equal("Expired", lateStored.Status);
            Assert.Equal("LatePayment", lateStored.PaymentStatus);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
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
            var endpoint = "/api/v1/reservations/" + booking.Reference + "/final-settlement";
            var evidence = new { billReference = "bill-1", eventId = "event-1", verifiedAt = now, status = "fully_settled" };

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            client.DefaultRequestHeaders.Add("X-Api-Key", await access.IssueAsync("Ordering", 30, [IntegrationAccess.AuthenticateOrdering], default));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            client.DefaultRequestHeaders.Add("X-Api-Key", await access.IssueAsync("POS", 30, [IntegrationAccess.WriteSettlements], default));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(endpoint, evidence with { status = "partial" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(endpoint, evidence)).StatusCode);

            var stored = await records.Find(x => x.Id == booking.Id).SingleAsync();
            Assert.Equal("Checked-In", stored.Status);
            Assert.Null(stored.CheckedOutUtc);
            Assert.Equal("event-1", stored.FinalSettlement?.EventId);
            Assert.Equal(1, stored.Revision);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
}
