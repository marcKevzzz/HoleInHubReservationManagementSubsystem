using System.Net;
using System.Text.RegularExpressions;
using HoleInHub.Business.Reservations;
using HoleInHub.Data.Context;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Data.Reservations;
using HoleInHub.Data.Website;
using HoleInHub.Web.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

public sealed class AccountHubAccessTests
{
    [Fact]
    public void PaymentHistoryUsesCustomerLabelsWithoutChangingStoredAuditValues()
    {
        Assert.Equal("Payment: Deposit received", HoleInHubReservationManagementSubsystem.ViewModels.ReservationLabels.History("Demo payment: DepositReceived"));
        Assert.Equal("Confirmed", HoleInHubReservationManagementSubsystem.ViewModels.ReservationLabels.History("Confirmed"));
    }
    [Theory]
    [InlineData("/my-profile")]
    [InlineData("/transactions")]
    public async Task AccountHubRequiresSignIn(string path)
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/account/sign-in", response.Headers.Location!.ToString());
    }
}

[Trait("Category", "Integration")]
public sealed class AccountHubIdentityTests
{
    [Fact]
    public async Task MyReservationsPagesOwnedUpcomingAndPastBookings()
    {
        var database = $"hih_account_pages_{Guid.NewGuid():N}";
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                ["MongoDb:DatabaseName"] = database,
                ["MongoDb:ReplicaSetName"] = "rs0"
            })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            var indexes = new Migration_035_AccountReservationHistory();
            await indexes.UpAsync(context.Database, default);
            await indexes.UpAsync(context.Database, default);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var owner = new AccountUser { Email = "history@example.test", EmailConfirmed = true };
            Assert.True((await users.CreateAsync(owner, "GoodPassword123!")).Succeeded);
            var now = DateTime.UtcNow;
            var rows = Enumerable.Range(1, 21).Select(number => new ReservationRecord
            {
                Id = $"upcoming-{number:D2}",
                Reference = $"HIH-PAGE-{number:D2}",
                AccountId = owner.Id,
                Service = "Regular",
                Status = "Confirmed",
                StartUtc = now.AddDays(2),
                EndUtc = now.AddDays(2).AddHours(1)
            }).ToList();
            rows.Add(new ReservationRecord
            {
                Id = "past",
                Reference = "HIH-PAST",
                AccountId = owner.Id,
                Service = "Regular",
                Status = "Completed",
                StartUtc = now.AddDays(-2),
                EndUtc = now.AddDays(-2).AddHours(1),
                History = [new HistoryRecord { Status = "Completed", Actor = "staff", Reason = "Detail-only audit history", AtUtc = now.AddDays(-2) }]
            });
            rows.Add(new ReservationRecord
            {
                Id = "foreign",
                Reference = "HIH-FOREIGN",
                AccountId = "another-account",
                Service = "Regular",
                Status = "Confirmed",
                StartUtc = now.AddDays(2),
                EndUtc = now.AddDays(2).AddHours(1)
            });
            await context.Database.GetCollection<ReservationRecord>("reservations").InsertManyAsync(rows);

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            var signIn = await client.GetStringAsync("/account/sign-in");
            using var signedIn = await client.PostAsync("/account/sign-in", Form(signIn, new() { ["Email"] = owner.Email, ["Password"] = "GoodPassword123!" }));
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
            var first = await client.GetStringAsync("/my-reservations?view=upcoming");
            Assert.Contains("Page 1 of 2", first);
            Assert.Contains("HIH-PAGE-01", first);
            Assert.DoesNotContain("HIH-PAGE-21", first);
            Assert.DoesNotContain("HIH-FOREIGN", first);
            Assert.DoesNotContain("HIH-PAST", first);
            var last = await client.GetStringAsync("/my-reservations?view=upcoming&page=2147483647");
            Assert.Contains("Page 2 of 2", last);
            Assert.Contains("HIH-PAGE-21", last);
            Assert.DoesNotContain("HIH-PAGE-20", last);
            var past = await client.GetStringAsync("/my-reservations?view=past");
            Assert.Contains("HIH-PAST", past);
            Assert.DoesNotContain("HIH-PAGE-01", past);
            Assert.DoesNotContain("Detail-only audit history", past);
            var history = await scope.ServiceProvider.GetRequiredService<ReservationService>().GetOwnedHistoryAsync(owner.Id, "past", 1, default);
            Assert.Equal(22, history.Counts["all"]);
            Assert.Equal(21, history.Counts["upcoming"]);
            Assert.Empty(Assert.Single(history.Items).History);
            Assert.Contains("Detail-only audit history", await client.GetStringAsync("/Reservations/Details/past"));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task ProfileUpdatesOnlyCurrentContactAndTransactionsContainOnlyOwnedDemoBookings()
    {
        var database = $"holeinhub_hub_test_{Guid.NewGuid():N}";
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                ["MongoDb:DatabaseName"] = database,
                ["MongoDb:ReplicaSetName"] = "rs0"
            })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await new AccountsMigration().UpAsync(context.Database, CancellationToken.None);
            await new Migration_002_Reservations().UpAsync(context.Database, CancellationToken.None);
            await new Migration_008_ServiceCatalog().UpAsync(context.Database, CancellationToken.None);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var owner = new AccountUser { Email = "owner@example.com", FirstName = "Original", LastName = "Owner", Phone = "09123456789", EmailConfirmed = true };
            var other = new AccountUser { Email = "other@example.com", FirstName = "Other", LastName = "Player", Phone = "09123456789" };
            Assert.True((await users.CreateAsync(owner, "GoodPassword123!")).Succeeded);
            other.EmailConfirmed = true;
            Assert.True((await users.CreateAsync(other, "GoodPassword123!")).Succeeded);
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            var signIn = await client.GetStringAsync("/account/sign-in");
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/account/sign-in", Form(signIn, new() { ["Email"] = owner.Email, ["Password"] = "GoodPassword123!" }))).StatusCode);
            var profile = await client.GetStringAsync("/my-profile");
            Assert.Contains("value=\"Original\"", profile);
            Assert.Contains(owner.Email, profile);
            Assert.DoesNotContain("name=\"Email\"", profile);
            Assert.DoesNotContain("class=\"account-menu-avatar\"", profile);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/my-profile/photo")).StatusCode);
            var images = context.Database.GetCollection<WebsiteImage>(WebsiteContentPersistence.ImageCollection);
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a93sAAAAASUVORK5CYII=");
            var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
            foreach (var (bytes, contentType) in new[] { (png, "image/png"), (gif, "image/gif") })
            {
                using var upload = PhotoForm(profile, bytes);
                Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/my-profile/photo", upload)).StatusCode);
                var stored = await images.Find(image => image.Id == "profile:" + owner.Id).SingleAsync();
                Assert.Equal(contentType, stored.ContentType);
                Assert.Equal(bytes, stored.Bytes);
                var photo = await client.GetAsync("/my-profile/photo");
                Assert.Equal(contentType, photo.Content.Headers.ContentType?.MediaType);
                Assert.Equal(bytes, await photo.Content.ReadAsByteArrayAsync());
            }
            var withPhoto = await client.GetStringAsync("/my-profile");
            Assert.Contains("class=\"account-menu-avatar\" src=\"/my-profile/photo\"", withPhoto);
            Assert.Equal(2, Regex.Matches(withPhoto, "src=\"/my-profile/photo\"").Count);
            using var invalidPhoto = PhotoForm(profile, "<svg/>"u8.ToArray());
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/my-profile/photo", invalidPhoto)).StatusCode);
            Assert.Equal(gif, await client.GetByteArrayAsync("/my-profile/photo"));
            Assert.Equal(1, await images.CountDocumentsAsync(_ => true));
            var publicPhoto = Uri.EscapeDataString("profile:" + owner.Id);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/website-content/images/" + publicPhoto)).StatusCode);
            using var otherClient = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            Assert.Equal(HttpStatusCode.Redirect, (await otherClient.GetAsync("/my-profile/photo")).StatusCode);
            var otherSignIn = await otherClient.GetStringAsync("/account/sign-in");
            Assert.Equal(HttpStatusCode.Redirect, (await otherClient.PostAsync("/account/sign-in", Form(otherSignIn, new() { ["Email"] = other.Email, ["Password"] = "GoodPassword123!" }))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync("/my-profile/photo")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/my-profile", new FormUrlEncodedContent(new Dictionary<string, string>()))).StatusCode);
            var invalid = await client.PostAsync("/my-profile", Form(profile, new() { ["FirstName"] = "Player2", ["LastName"] = "Changed", ["Phone"] = "bad" }));
            Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
            Assert.Contains("Enter at least two letters.", await invalid.Content.ReadAsStringAsync());
            Assert.Equal("Original", (await users.FindByIdAsync(owner.Id))!.FirstName);
            var saved = await client.PostAsync("/my-profile", Form(profile, new()
            {
                ["FirstName"] = "Updated",
                ["LastName"] = "Player",
                ["Birthdate"] = "1990-01-01",
                ["Phone"] = "09987654321",
                ["Email"] = "attacker@example.com",
                ["Id"] = other.Id,
                ["Roles"] = "Admin"
            }));
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            var current = (await users.FindByIdAsync(owner.Id))!;
            Assert.Equal("Updated", current.FirstName);
            Assert.Equal(new DateOnly(1990, 1, 1), current.Birthdate);
            Assert.Equal(owner.Email, current.Email);
            Assert.Equal(new[] { "Customer" }, current.Roles);
            Assert.Equal("Other", (await users.FindByIdAsync(other.Id))!.FirstName);
            var booking = await client.GetStringAsync("/Reservations/Create");
            Assert.Contains("value=\"Updated\"", booking);
            Assert.Contains("value=\"1990-01-01\"", booking);
            Assert.Contains("value=\"09987654321\"", booking);
            var now = DateTime.UtcNow;
            var refunded = Record(owner.Id, "OWN-REFUND", "Regular", "Refunded", now);
            refunded.Status = "Cancelled";
            refunded.DepositDeadlineUtc = now.AddDays(-3);
            refunded.PaymentReference = "ORIGINAL-POS-RECEIPT";
            refunded.PosDeposit = new("paid-event", refunded.PaymentReference, 20000m, now.AddDays(-3), "venue");
            refunded.PosDepositRefund = new("refund-event", refunded.PaymentReference, 20000m, now, "manager")
            { RefundReference = "RETURNED-RECEIPT" };
            await context.Database.GetCollection<ReservationRecord>("reservations").InsertManyAsync(new[]
            {
                Record(owner.Id, "OWN-DEMO", "WholeShop", "DepositReceived", now),
                Record(other.Id, "OTHER-DEMO", "WholeShop", "DepositReceived", now),
                Record(owner.Id, "ORDINARY-BOOKING", "Regular", "NotRequired", now),
                refunded
            });
            var transactions = await client.GetStringAsync("/transactions");
            Assert.Contains("OWN-DEMO", transactions);
            Assert.Contains("DEMO-PAYMENT-REF", transactions);
            Assert.Contains("OWN-REFUND", transactions);
            Assert.Contains("ORIGINAL-POS-RECEIPT", transactions);
            Assert.Contains("Deposit refunded", transactions);
            Assert.Contains("Amount refunded", transactions);
            Assert.Contains("Refund recorded", transactions);
            Assert.Contains("Deposit refunded", await client.GetStringAsync($"/Reservations/Details/{refunded.Id}"));
            Assert.Contains("₱40,000.00", WebUtility.HtmlDecode(transactions));
            Assert.Contains("₱20,000.00", WebUtility.HtmlDecode(transactions));
            Assert.DoesNotContain("OTHER-DEMO", transactions);
            Assert.DoesNotContain("ORDINARY-BOOKING", transactions);
            Assert.DoesNotContain("No money is collected", transactions);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    private static ReservationRecord Record(string owner, string reference, string service, string payment, DateTime now) => new()
    {
        AccountId = owner,
        Reference = reference,
        Service = service,
        Status = "Completed",
        PaymentStatus = payment,
        PaymentReference = "DEMO-PAYMENT-REF",
        RentalTotal = 40000m,
        DepositAmount = 20000m,
        CreatedUtc = now,
        StartUtc = now.AddDays(-2),
        EndUtc = now.AddDays(-1),
        ReviewDeadlineUtc = now.AddDays(-3),
        IdempotencyKey = reference
    };

    private static FormUrlEncodedContent Form(string html, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        Assert.NotEmpty(fields["__RequestVerificationToken"]);
        return new FormUrlEncodedContent(fields);
    }

    private static MultipartFormDataContent PhotoForm(string html, byte[] bytes)
    {
        var token = WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        Assert.NotEmpty(token);
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        form.Add(new ByteArrayContent(bytes), "photo", "avatar.png");
        return form;
    }
}
