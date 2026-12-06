using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using HoleInHub.Business.Reservations;
using HoleInHub.Data.Configuration;
using HoleInHub.Data.Context;
using HoleInHub.Data.Entities;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Data.Reservations;
using HoleInHub.Data.Services;
using HoleInHub.Web.Accounts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

[Trait("Category", "Integration")]
public sealed class GuestBookingFlowTests
{
    private sealed class SwitchableContext(IMongoDbContext inner) : IMongoDbContext
    {
        public bool Offline { get; set; }
        public int Reads { get; private set; }
        public int? FailOnRead { get; set; }
        private void Check() { Reads++; if (Offline || Reads == FailOnRead) { throw new TimeoutException("sensitive database details"); } }
        public IMongoClient Client { get { Check(); return inner.Client; } }
        public IMongoDatabase Database { get { Check(); return inner.Database; } }
        public IMongoCollection<MigrationRecord> Migrations => inner.Migrations;
        public IMongoCollection<MigrationLease> MigrationLeases => inner.MigrationLeases;
        public IMongoCollection<SystemHeartbeat> SystemHeartbeats => inner.SystemHeartbeats;
        public Task<bool> PingAsync(CancellationToken ct = default) => Offline ? Task.FromResult(false) : inner.PingAsync(ct);
    }
    private static readonly DateTimeOffset TestNow = new(DateTime.UtcNow.Date.AddDays(1).AddHours(4), TimeSpan.Zero);
    private sealed class BookingClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => TestNow;
    }
    private static WebApplicationFactory<Program> Factory(string database, string environment = "Development", bool bookingLimits = false) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        builder.UseEnvironment(environment).ConfigureLogging(logging => logging.ClearProviders())
        .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
            ["MongoDb:DatabaseName"] = database,
            ["MongoDb:ReplicaSetName"] = "rs0",
            ["CustomerBookingLimits:Enabled"] = bookingLimits.ToString(),
            ["ReservationPolicy:Approved"] = "true",
            ["ReservationPolicy:DurationsApproved"] = "true",
            ["ReservationPolicy:ReviewStart"] = "00:00:00",
            ["ReservationPolicy:ReviewEnd"] = "1.00:00:00",
            ["ReservationPolicy:ReviewDays:0"] = "0",
            ["ReservationPolicy:ReviewDays:1"] = "1",
            ["ReservationPolicy:ReviewDays:2"] = "2",
            ["ReservationPolicy:ReviewDays:3"] = "3",
            ["ReservationPolicy:ReviewDays:4"] = "4",
            ["ReservationPolicy:ReviewDays:5"] = "5",
            ["ReservationPolicy:ReviewDays:6"] = "6",
            ["ReservationPolicy:StaffEmails:0"] = "staff@example.test",
            ["ReservationPolicy:DemoPaymentsEnabled"] = "true",
            ["AccountEmail:PublicBaseUrl"] = "https://localhost",
            ["Smtp:Host"] = ""
        })).ConfigureServices(services => services.AddSingleton<TimeProvider>(new BookingClock())));
    private static HttpClient Client(WebApplicationFactory<Program> factory) => factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
    private static async Task SignInStaffAsync(HttpClient client, string email, IServiceProvider services)
    {
        client.DefaultRequestHeaders.Add("X-Test-Desktop", "approved");
        const string pin = "048217";
        var users = services.GetRequiredService<UserManager<AccountUser>>();
        var staff = (await users.FindByEmailAsync(email))!;
        var access = services.GetRequiredService<StaffPinAccess>();
        var hasher = services.GetRequiredService<IPasswordHasher<AccountUser>>();
        var pins = services.GetRequiredService<HoleInHub.Business.Accounts.StaffPinService>();
        Assert.True(await pins.TrySaveAsync(staff.Id, hasher.HashPassword(staff, access.PinInput(staff, pin)), staff.SecurityStamp, default));
        using var signIn = await StaffPinAccessTests.SubmitAsync(client, "/staff/sign-in",
            new() { ["Pin"] = pin });
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
    }
    private static string Csrf(string html) => WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    private static async Task Seed(IMongoDbContext context)
    {
        await new AccountsMigration().UpAsync(context.Database, default);
        await new Migration_002_Reservations().UpAsync(context.Database, default);
        await new Migration_004_BookingProcess().UpAsync(context.Database, default);
        await new Migration_005_GoogleAccounts().UpAsync(context.Database, default);
        await new Migration_006_SchemaHardening().UpAsync(context.Database, default);
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
    }
    private static Dictionary<string, string> Form(string html, string service = "Regular") => new()
    {
        ["__RequestVerificationToken"] = Csrf(html),
        ["Service"] = service,
        ["Date"] = TestNow.AddDays(1).ToString("yyyy-MM-dd"),
        ["StartTime"] = service == "WholeShop" ? "15:00" : "14:00",
        ["DurationMinutes"] = service == "WholeShop" ? "360" : "60",
        ["ResourceIds"] = "bay-2",
        ["ContactBirthdate"] = "1990-01-01",
        ["ContactAddress"] = "Quezon City",
        ["FirstName"] = "Guest",
        ["LastName"] = "Player",
        ["Phone"] = "09123456789",
        ["Email"] = "guest@example.test",
        ["PrivacyAccepted"] = "true",
        ["IdempotencyKey"] = Guid.NewGuid().ToString("N"),
        ["Attendees"] = "3"
    };
    [Fact]
    public async Task PublicBookingRequiresAnActiveServiceEvenAfterACodeWasIssued()
    {
        var database = "hih_booking_catalog_" + Guid.NewGuid().ToString("N");
        await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            using var client = Client(factory);
            var catalog = context.Database.GetCollection<ServiceCatalogRecord>("service_catalog");
            var disable = Builders<ServiceCatalogRecord>.Update.Set(item => item.Active, false);
            await catalog.UpdateManyAsync(item => item.Id != "Regular", disable);
            var page = await client.GetStringAsync("/appointment?service=Regular");
            Assert.Contains("id=\"service-Regular\"", page);
            Assert.DoesNotContain("id=\"service-VIP\"", page);
            var unavailable = await client.GetStringAsync("/Reservations/Create?service=VIP");
            Assert.Contains("This service is no longer available.", unavailable);
            Assert.DoesNotContain("id=\"reservation-form\"", unavailable);

            var form = Form(page);
            var formAction = Regex.Match(page, "<form\\b(?=[^>]*id=\"reservation-form\")[^>]*action=\"([^\"]+)\"").Groups[1].Value;
            Assert.NotEmpty(formAction);
            using var issued = await client.PostAsync(WebUtility.HtmlDecode(formAction), new FormUrlEncodedContent(form));
            Assert.Equal("/Reservations/Verify", issued.Headers.Location?.ToString());
            var verification = await client.GetStringAsync("/Reservations/Verify");
            var message = await context.Database.GetCollection<OutboxRecord>("outbox")
                .Find(item => item.Subject == "Your booking verification code").SingleAsync();
            var code = Regex.Match(scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("BookingEmail").Unprotect(message.Body[10..]), "[0-9]{6}").Value;

            await catalog.UpdateOneAsync(item => item.Id == "Regular", disable);
            using var rejected = await client.PostAsync("/Reservations/Verify", new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(verification), ["code"] = code }));
            Assert.Contains("This service is no longer available.", await rejected.Content.ReadAsStringAsync());
            Assert.Equal(0, await context.Database.GetCollection<ReservationRecord>("reservations")
                .CountDocumentsAsync(FilterDefinition<ReservationRecord>.Empty));

            await catalog.DeleteOneAsync(item => item.Id == "Regular");
            var address = $"date={form["Date"]}&startTime=14:00&durationMinutes=60&service=Regular";
            foreach (var action in new[] { "CheckAvailability", "BayDay", "RentalQuote" })
            {
                using var response = await client.GetAsync($"/Reservations/{action}?{address}");
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            using var stale = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            var empty = await stale.Content.ReadAsStringAsync();
            Assert.Contains("No services are available for online booking right now.", empty);
            Assert.DoesNotContain("id=\"reservation-form\"", empty);
            Assert.DoesNotContain("id=\"service-Regular\"", empty);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task GuestCanRegisterForAPublishedKpgaPackageAndHoldEveryLessonSeat()
    {
        var database = $"hih_package_{Guid.NewGuid():N}";
        await using var baseFactory = Factory(database);
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ReservationPolicy:SharedClassesEnabled"] = "true" })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<ReservationPersistence>();
        try
        {
            await Seed(context);
            await new Migration_025_SharedGroupClasses().UpAsync(context.Database, default);
            await new Migration_026_ClassPackages().UpAsync(context.Database, default);
            using var guest = Client(factory);
            var page = await guest.GetStringAsync("/Reservations/Create?service=KpgaGroup");
            Assert.Contains("There are no published classes with seats available.", page);
            Assert.DoesNotContain("id=\"booking-submit\"", page);

            var form = Form(await guest.GetStringAsync("/Reservations/Create"), "KpgaGroup");
            form.Remove("ResourceIds");
            form["ClassSessionId"] = form["ReviewedClassSessionId"] = "PKG-NOT-PUBLISHED";
            form["learnerCount"] = form["ReviewedLearnerCount"] = form["Attendees"] = "1";
            form["Learners[0].FirstName"] = "Guest";
            form["Learners[0].LastName"] = "Player";
            form["Learners[0].Age"] = "30";
            using var unavailable = await guest.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.OK, unavailable.StatusCode);
            Assert.Contains("There are no published classes with seats available.", await unavailable.Content.ReadAsStringAsync());
            Assert.False(await context.Database.GetCollection<ReservationRecord>("reservations")
                .Find(FilterDefinition<ReservationRecord>.Empty).AnyAsync());

            var now = TestNow.UtcDateTime;
            var firstLesson = now.Date.AddDays(7).AddHours(7);
            var sessions = new List<string>();
            for (var week = 0; week < 4; week++)
            {
                var start = firstLesson.AddDays(week * 7);
                var lesson = await store.PublishClassAsync(new ClassSessionRecord
                {
                    StartUtc = start,
                    EndUtc = start.AddHours(1),
                    ResourceIds = ["bay-2"],
                    Capacity = 4,
                    PricePerLearner = 625,
                    CreatedBy = "manager"
                }, now, default);
                sessions.Add(lesson.ClassSessionId);
            }

            var package = await store.PublishPackageAsync("KpgaGroup", sessions.ToArray(), PricingRules.Default("KpgaGroup"), now, default);
            guest.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ko-KR");
            var korean = WebUtility.HtmlDecode(await guest.GetStringAsync($"/Reservations/Create?service=KpgaGroup&classSessionId={package.PackageId}"));
            Assert.Contains("주소 *", korean);
            Assert.Contains("플레이하지 않는 동반 인원(총인원에 포함)", korean);
            Assert.Contains("잔여 4석", korean);
            Assert.Contains("총 4회 수업", korean);
            var invalidAddress = Form(korean);
            invalidAddress["ContactAddress"] = "";
            using var invalid = await guest.PostAsync("/Reservations/Create", new FormUrlEncodedContent(invalidAddress));
            Assert.Contains("주소를 입력해 주세요.", WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()));
            guest.DefaultRequestHeaders.AcceptLanguage.Clear();
            page = await guest.GetStringAsync($"/Reservations/Create?service=KpgaGroup&classSessionId={package.PackageId}");
            Assert.Contains($"data-program=\"{package.PackageId}\"", page);
            form["__RequestVerificationToken"] = Csrf(page);
            form["ClassSessionId"] = form["ReviewedClassSessionId"] = package.PackageId;

            using var submitted = await Verify(guest, context, scope.ServiceProvider, form);
            var booking = await context.Database.GetCollection<ReservationRecord>("reservations")
                .Find(FilterDefinition<ReservationRecord>.Empty).SingleAsync();
            Assert.Equal("Pending", booking.Status);
            Assert.Equal(package.PackageId, booking.PackageId);
            Assert.Equal(sessions, booking.PackageSeats!.Select(seat => seat.SessionId));
            foreach (var session in sessions)
            {
                Assert.Equal(1, (await store.ClassAsync(session, default))!.HeldSeats);
            }

            var token = WebUtility.UrlDecode(submitted.Headers.Location!.ToString().Split("token=")[1]);
            var status = await guest.GetStringAsync($"/Reservations/Status/{booking.Id}?token={token}");
            Assert.Contains("Cancel registration", status);
            Assert.DoesNotContain("/Reservations/Change", status);
            var changeUrl = $"/Reservations/Change/{booking.Id}?token={token}";
            Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync(changeUrl)).StatusCode);
            var cancellation = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Csrf(status),
                ["token"] = token
            };
            Assert.Equal(HttpStatusCode.BadRequest, (await guest.PostAsync(changeUrl, new FormUrlEncodedContent(cancellation))).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await guest.PostAsync($"/Reservations/RequestCancellation/{booking.Id}",
                new FormUrlEncodedContent(cancellation))).StatusCode);
            var cancelled = await context.Database.GetCollection<ReservationRecord>("reservations").Find(x => x.Id == booking.Id).SingleAsync();
            Assert.Equal("Cancelled", cancelled.Status);
            Assert.Null(cancelled.ScheduleChange);
            foreach (var session in sessions)
            {
                Assert.Equal(0, (await store.ClassAsync(session, default))!.HeldSeats);
            }
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    private static async Task<HttpResponseMessage> Verify(HttpClient client, IMongoDbContext context, IServiceProvider services,
        Dictionary<string, string> form, string expectedDestination = "/Reservations/Confirmation/")
    {
        var sent = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.Equal("/Reservations/Verify", sent.Headers.Location!.ToString());
        Assert.Equal(0, await context.Database.GetCollection<ReservationRecord>("reservations").CountDocumentsAsync(FilterDefinition<ReservationRecord>.Empty));
        var page = await client.GetStringAsync(sent.Headers.Location);
        Assert.Contains("account-code-page", page);
        Assert.DoesNotContain("site-header", page);
        Assert.DoesNotContain("site-footer", page);
        Assert.Contains("autocomplete=\"one-time-code\"", page);
        Assert.Contains("data-code-slots", page);
        var email = await context.Database.GetCollection<OutboxRecord>("outbox").Find(x => x.Subject == "Your booking verification code").SingleAsync();
        Assert.StartsWith("protected:", email.Body);
        var plain = services.GetRequiredService<IDataProtectionProvider>().CreateProtector("BookingEmail").Unprotect(email.Body[10..]);
        var code = Regex.Match(plain, "[0-9]{6}").Value;
        var challenge = await context.Database.GetCollection<GuestVerificationRecord>("guest_verifications").Find(FilterDefinition<GuestVerificationRecord>.Empty).SingleAsync();
        Assert.NotEqual(code, challenge.CodeHash); Assert.NotNull(challenge.ProtectedContext);
        var wrong = await client.PostAsync("/Reservations/Verify", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(page), ["code"] = "000000" }));
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Equal(0, await context.Database.GetCollection<ReservationRecord>("reservations").CountDocumentsAsync(FilterDefinition<ReservationRecord>.Empty));
        var verified = await client.PostAsync("/Reservations/Verify", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(await wrong.Content.ReadAsStringAsync()), ["code"] = code }));
        Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        Assert.Contains(expectedDestination, verified.Headers.Location!.ToString());
        return verified;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuestMustCompleteTheDepositBeforeStaffReviewAndCanLoseAnUnpaidHold(bool noCharge)
    {
        var database = "test_guest_deposit_" + Guid.NewGuid().ToString("N");
        await using var factory = Factory(database).WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ReservationPolicy:ReservationDepositsEnabled"] = "true",
                ["ReservationPolicy:PreviewDepositsEnabled"] = noCharge.ToString()
            })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            var catalog = context.Database.GetCollection<ServiceCatalogRecord>("service_catalog");
            await catalog.UpdateOneAsync(x => x.Id == "Regular", Builders<ServiceCatalogRecord>.Update
                .Set(x => x.DepositType, "Peso").Set(x => x.DepositValue, 500m).Set(x => x.DepositMinimumMinutes, 240));
            using var client = Client(factory);
            var form = Form(await client.GetStringAsync("/Reservations/Create?service=Regular"));
            form["DurationMinutes"] = "240";
            var quote = await client.GetFromJsonAsync<JsonElement>(
                $"/Reservations/RentalQuote?service=Regular&date={form["Date"]}&startTime=14:00&durationMinutes=240");
            form["QuoteKey"] = quote.GetProperty("quoteKey").GetString()!;
            Assert.Equal(500m, quote.GetProperty("depositAmount").GetDecimal());
            var total = quote.GetProperty("rentalTotal").GetDecimal();
            using var submitted = await Verify(client, context, scope.ServiceProvider, form, "/Reservations/Checkout/");
            var location = submitted.Headers.Location!;
            var checkout = await client.GetStringAsync(location);
            Assert.Contains("Complete your deposit", checkout);
            Assert.Contains($"₱{total:N2}", checkout);
            Assert.Contains("₱500.00", checkout);
            Assert.Contains($"₱{total - 500m:N2}", checkout);
            var records = context.Database.GetCollection<ReservationRecord>("reservations");
            var booking = await records.Find(x => x.IdempotencyKey == form["IdempotencyKey"]).SingleAsync();
            Assert.Equal("AwaitingDeposit", booking.PaymentStatus);
            Assert.Equal(TestNow.UtcDateTime.AddHours(1), booking.DepositDeadlineUtc);
            var store = new ReservationPersistence(context);
            Assert.Single(await store.ReviewQueueAsync("deposit", TestNow.UtcDateTime, null, false, default));
            Assert.Empty(await store.ReviewQueueAsync("pending", TestNow.UtcDateTime, null, false, default));
            Assert.False(await store.TransitionAsync(booking.Id, "approve", "staff", TestNow.UtcDateTime, [], default));
            if (noCharge)
            {
                Assert.Contains("Payment preview</p>", checkout);
                Assert.Contains("Proceed to payment", checkout);
                Assert.DoesNotContain("No money will be collected.", checkout);
                Assert.DoesNotContain("demo", checkout, StringComparison.OrdinalIgnoreCase);
                var token = WebUtility.HtmlDecode(Regex.Match(checkout, "name=\"token\" value=\"([^\"]*)\"").Groups[1].Value);
                var payment = new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(checkout), ["token"] = token };
                using var completed = await client.PostAsync(location, new FormUrlEncodedContent(payment));
                Assert.Equal(HttpStatusCode.Redirect, completed.StatusCode);
                var receipt = await client.GetStringAsync(completed.Headers.Location);
                Assert.DoesNotContain("Deposit step completed", receipt);
                Assert.DoesNotContain("No money was collected", receipt);
                Assert.Contains("data-state=\"Confirmed\">Confirmed</p>", receipt);
                Assert.Contains("Deposit paid · Demo", WebUtility.HtmlDecode(receipt));
                using var replay = await client.PostAsync(location, new FormUrlEncodedContent(payment));
                Assert.Equal(completed.Headers.Location, replay.Headers.Location);
                var saved = await records.Find(x => x.Id == booking.Id).SingleAsync();
                Assert.Equal("Confirmed", saved.Status);
                Assert.Equal("DepositReceived", saved.PaymentStatus);
                Assert.Null(saved.PosDeposit);
                Assert.Null(saved.PaymentReference);
                Assert.Single(saved.History, item => item.EventType == "DemoPaymentRecorded" && item.Actor == "Local checkout");
                Assert.Empty(await store.ReviewQueueAsync("pending", TestNow.UtcDateTime, null, false, default));
                return;
            }
            Assert.DoesNotContain("Proceed to payment", checkout);
            await store.ExpireAsync(booking.DepositDeadlineUtc!.Value, [], default);
            Assert.Equal("Expired", (await records.Find(x => x.Id == booking.Id).SingleAsync()).Status);
            Assert.Empty(await store.ReviewQueueAsync("deposit", booking.DepositDeadlineUtc.Value, null, false, default));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Theory]
    [InlineData("Attendees", "invalid", "Attendees")]
    [InlineData("FirstName", "Guest2", "FirstName")]
    [InlineData("LastName", "Player٣", "LastName")]
    [InlineData("Phone", "+63912345678", "Phone")]
    [InlineData("Phone", "0912abc6789", "Phone")]
    [InlineData("StartTime", "01:00", "")]
    public async Task FailedSubmissionProvidesFieldKeysForWizardFeedback(string field, string value, string expectedKey)
    {
        var database = "hih_feedback_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var client = Client(factory);
            var form = Form(await client.GetStringAsync("/Reservations/Create")); form[field] = value;
            var response = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            var keys = JsonSerializer.Deserialize<string[]>(WebUtility.HtmlDecode(Regex.Match(html, "data-error-fields=\"([^\"]*)\"").Groups[1].Value));
            Assert.Contains(expectedKey, keys!);
            Assert.Contains("validation-summary-errors", html);
            Assert.Equal(0, await context.Database.GetCollection<ReservationRecord>("reservations").CountDocumentsAsync(FilterDefinition<ReservationRecord>.Empty));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task SubmitStartsVerificationWithoutCreatingCapacityHold()
    {
        var database = "hih_submit_verify_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var client = Client(factory);
            var form = Form(await client.GetStringAsync("/Reservations/Create")); form["Attendees"] = "3";
            var submitted = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.Redirect, submitted.StatusCode);
            Assert.Equal("/Reservations/Verify", submitted.Headers.Location!.ToString());
            Assert.Equal(0, await context.Database.GetCollection<ReservationRecord>("reservations").CountDocumentsAsync(FilterDefinition<ReservationRecord>.Empty));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task GuestCanVerifySubmitTrackAndRequestCancellationWithoutJavaScript()
    {
        var database = "hih_guest_flow_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var client = Client(factory); var html = await client.GetStringAsync("/Reservations/Create"); var form = Form(html); form["DurationMinutes"] = "30";
            var submitted = await Verify(client, context, scope.ServiceProvider, form); Assert.Equal(HttpStatusCode.Redirect, submitted.StatusCode);
            var link = submitted.Headers.Location!.ToString(); var status = await client.GetStringAsync(link); Assert.Contains("Pending", status);
            Assert.Contains("data-toast-seed data-kind=\"success\"", status);
            Assert.Contains("data-toast-title>Request received</strong>", status);
            Assert.DoesNotContain("data-toast-seed", await client.GetStringAsync(link));
            var saved = await context.Database.GetCollection<ReservationRecord>("reservations").Find(FilterDefinition<ReservationRecord>.Empty).SingleAsync();
            Assert.Equal(3, saved.Attendees);
            var party = Assert.Single(saved.Participants);
            Assert.Equal((3, 0), (party.Players, party.NonPlayers));
            Assert.Equal(30, (saved.ReviewDeadlineUtc - saved.CreatedUtc).TotalMinutes);
            var retry = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.Redirect, retry.StatusCode); Assert.Equal(link, retry.Headers.Location!.ToString());
            Assert.Equal(1, await context.Database.GetCollection<ReservationRecord>("reservations").CountDocumentsAsync(FilterDefinition<ReservationRecord>.Empty));
            using var stranger = Client(factory); Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/Reservations/Status/" + saved.Id)).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await stranger.GetAsync("/BookingReview")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Reservations/RequestCancellation/" + saved.Id, new FormUrlEncodedContent(new Dictionary<string, string>()))).StatusCode);
            var token = WebUtility.UrlDecode(link.Split("token=")[1]);
            status = await client.GetStringAsync("/Reservations/Status/" + saved.Id + "?token=" + token);
            var cancellation = await client.PostAsync("/Reservations/RequestCancellation/" + saved.Id, new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(status), ["token"] = token }));
            Assert.Equal(HttpStatusCode.Redirect, cancellation.StatusCode);
            Assert.Equal("Cancelled", (await scope.ServiceProvider.GetRequiredService<ReservationService>().GetStaffAsync(saved.Id, default))!.Status);
            var email = await context.Database.GetCollection<OutboxRecord>("outbox").Find(x => x.Id == saved.Id + ":submitted").SingleAsync();
            var receipt = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("BookingEmail").Unprotect(email.Body[10..]);
            Assert.Contains($"Reservation ID: {saved.Reference}", email.Subject);
            Assert.Contains("Reservation status: Pending", receipt);
            Assert.Contains("Number of guests: 3", receipt);
            Assert.Contains("Asia/Manila", receipt);
            var emailedPath = Regex.Match(receipt, "https://localhost([^ ]+)").Groups[1].Value;
            Assert.Contains(saved.Reference, await stranger.GetStringAsync(emailedPath));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task WholeShopDemoCheckoutConfirmsAndUsesServerQuote()
    {
        var database = "hih_checkout_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var client = Client(factory); var form = Form(await client.GetStringAsync("/Reservations/Create"), "WholeShop");
            form["RentalTotal"] = "1"; form["DepositAmount"] = "0";
            var submitted = await Verify(client, context, scope.ServiceProvider, form); Assert.Equal(HttpStatusCode.Redirect, submitted.StatusCode);
            var confirmation = await client.GetStringAsync(submitted.Headers.Location);
            Assert.Contains("<h1>Your reservation</h1>", confirmation);
            Assert.Contains("data-state=\"Pending\">Pending</p>", confirmation);
            var location = WebUtility.HtmlDecode(Regex.Match(confirmation, "href=\"([^\"]*Checkout[^\"]*)\"").Groups[1].Value);
            Assert.DoesNotContain("No real money", confirmation);
            Assert.Contains("Review deposit", confirmation);
            var checkout = await client.GetStringAsync(location);
            Assert.Contains("Remaining balance", checkout);
            Assert.DoesNotContain("Simulate", checkout);
            var token = WebUtility.HtmlDecode(Regex.Match(checkout, "name=\"token\" value=\"([^\"]*)\"").Groups[1].Value);
            var paid = await client.PostAsync(location, new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(checkout), ["token"] = token, ["outcome"] = "failure" })); Assert.Equal(HttpStatusCode.Redirect, paid.StatusCode);
            var receipt = await client.GetStringAsync(paid.Headers.Location);
            Assert.Contains("data-state=\"Confirmed\">Confirmed</p>", receipt);
            Assert.DoesNotContain("site-footer", receipt);
            var saved = await context.Database.GetCollection<ReservationRecord>("reservations").Find(FilterDefinition<ReservationRecord>.Empty).SingleAsync();
            Assert.Equal("Confirmed", saved.Status); Assert.Equal("DepositReceived", saved.PaymentStatus); var quote = BookingRules.DemoRentalTotal(DateOnly.Parse(form["Date"]), 360); Assert.Equal(quote, saved.RentalTotal); Assert.Equal(quote / 2, saved.DepositAmount); Assert.Equal(7, saved.ResourceIds.Length);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task GuestReceiptExplainsReleasedHoldAtReviewDeadline()
    {
        var database = "hih_overdue_receipt_" + Guid.NewGuid().ToString("N");
        await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            using var guest = Client(factory);
            var form = Form(await guest.GetStringAsync("/Reservations/Create"));
            var submitted = await Verify(guest, context, scope.ServiceProvider, form);
            var reservations = context.Database.GetCollection<ReservationRecord>("reservations");
            await reservations.UpdateOneAsync(x => x.IdempotencyKey == form["IdempotencyKey"],
                Builders<ReservationRecord>.Update.Set(x => x.ReviewDeadlineUtc, TestNow.UtcDateTime));
            var receipt = await guest.GetStringAsync(submitted.Headers.Location);
            Assert.Contains("The bay hold has been released.", receipt);
            Assert.DoesNotContain("Your selected bays are held", receipt);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task SubmittedReceiptIsAcceptedByLocalSmtpAfterDecryption()
    {
        var database = "hih_smtp_acceptance_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var client = Client(factory);
            var form = Form(await client.GetStringAsync("/Reservations/Create"));
            form["Email"] = "acceptance-" + Guid.NewGuid().ToString("N") + "@example.test";
            await Verify(client, context, scope.ServiceProvider, form);
            var record = await context.Database.GetCollection<ReservationRecord>("reservations").Find(FilterDefinition<ReservationRecord>.Empty).SingleAsync();
            var receipt = await context.Database.GetCollection<OutboxRecord>("outbox").Find(x => x.Id == record.Id + ":submitted").SingleAsync();
            Assert.True(await scope.ServiceProvider.GetRequiredService<HoleInHub.Business.Accounts.NotificationService>().IsEligibleAsync(
                new(receipt.Id, receipt.Recipient, receipt.Subject, receipt.Body, receipt.ReservationId, receipt.RequiredStatus, null), default));
            var sender = new SmtpEmailSender(Options.Create(new SmtpOptions
            { Host = "127.0.0.1", Port = 1025, UseStartTls = false, From = "acceptance@holeinhub.test" }),
                scope.ServiceProvider.GetRequiredService<IHostEnvironment>(), scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await sender.SendAsync(new(receipt.Id, receipt.Recipient, receipt.Subject, receipt.Body, receipt.ReservationId, receipt.RequiredStatus, null), timeout.Token);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Theory]
    [InlineData("Regular", "approve", "Confirmed")]
    [InlineData("Regular", "reject", "Rejected")]
    [InlineData("VIP", "approve", "Confirmed")]
    [InlineData("PhilippineCoach", "approve", "Confirmed")]
    [InlineData("KpgaPro", "approve", "Confirmed")]
    public async Task GuestSubmissionStaffDecisionAndCancellationKeepStatusCapacityAndNotificationsConsistent(string bookingService, string decision, string expected)
    {
        var database = "hih_process_acceptance_" + Guid.NewGuid().ToString("N");
        using var certificate = StaffPinAccessTests.DesktopCertificate(TestNow);
        await using var baseFactory = Factory(database);
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StaffPin:Enabled"] = "true",
                ["StaffPin:Host"] = "localhost",
                ["StaffPin:Pepper"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["StaffPin:DesktopFingerprints:0"] = certificate.GetCertHashString(HashAlgorithmName.SHA256)
            }))
            .ConfigureServices(services => services.AddSingleton<IStartupFilter>(new StaffPinAccessTests.DesktopTlsFixture(certificate))));
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var guest = Client(factory);
            var form = Form(await guest.GetStringAsync("/Reservations/Create"), bookingService);
            var service = scope.ServiceProvider.GetRequiredService<ReservationService>();
            if (bookingService == "VIP")
            {
                form["ResourceIds"] = (await service.GetCatalogAsync(default)).First(bay => bay.Service == "VIP").Id;
            }
            if (BookingRules.IsCoaching(bookingService))
            {
                form["Attendees"] = "1";
                var date = TestNow.AddDays(1);
                while (date.DayOfWeek != DayOfWeek.Tuesday) { date = date.AddDays(1); }
                form["Date"] = date.ToString("yyyy-MM-dd");
                form["StartTime"] = "15:00";
            }
            var submitted = await Verify(guest, context, scope.ServiceProvider, form);
            var link = submitted.Headers.Location!.ToString();
            var record = await context.Database.GetCollection<ReservationRecord>("reservations").Find(FilterDefinition<ReservationRecord>.Empty).SingleAsync();
            Assert.Equal("Pending", record.Status);
            async Task<bool> BayAvailable() => (await service.GetAvailabilityAsync(DateOnly.FromDateTime(record.StartUtc.AddHours(8)),
                TimeOnly.FromDateTime(record.StartUtc.AddHours(8)), 60, BookingRules.ResourceService(bookingService), default))
                .Single(x => x.Resource.Id == record.ResourceIds.Single()).Available;
            Assert.False(await BayAvailable());
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync("/BookingReview/Details/" + record.Id)).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync("/BookingReview?reference=" + record.Reference)).StatusCode);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var staff = new AccountUser { Email = "acceptance-staff@example.test", EmailConfirmed = true, Roles = ["Staff"] };
            Assert.True((await users.CreateAsync(staff, "TestingPassword123!")).Succeeded);
            staff.Roles = ["Staff"]; Assert.True((await users.UpdateAsync(staff)).Succeeded);
            using var staffClient = Client(factory);
            await SignInStaffAsync(staffClient, staff.Email, scope.ServiceProvider);
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync("/staff/review-queue")).StatusCode);
            var queuePage = await staffClient.GetStringAsync("/staff/review-queue/pending");
            Assert.Contains(record.Reference, queuePage);
            Assert.DoesNotContain("Bay schedule", queuePage);
            Assert.Contains("Pending reviews", queuePage);
            var overdueQueue = await staffClient.GetStringAsync("/staff/review-queue/overdue");
            Assert.DoesNotContain(record.Reference, overdueQueue);
            Assert.Contains("Overdue requests", overdueQueue);
            var day = TimeZoneInfo.ConvertTimeFromUtc(record.StartUtc, ReservationRules.Manila).ToString("yyyy-MM-dd");
            var workspace = await staffClient.GetStringAsync($"/BookingReview?date={day}&reference={record.Reference.ToLowerInvariant()}");
            Assert.Contains("Bay schedule", workspace);
            Assert.Contains($"data-reference=\"{record.Reference}\"", workspace);
            var guestSearch = await staffClient.GetStringAsync("/staff?reference=" + Uri.EscapeDataString($"{record.FirstName} {record.LastName}"));
            Assert.Contains($"data-reference=\"{record.Reference}\"", guestSearch);
            Assert.DoesNotContain(record.Email, workspace);
            var review = await staffClient.GetStringAsync("/BookingReview/Details/" + record.Id);
            if (BookingRules.IsCoaching(bookingService))
            {
                Assert.DoesNotContain("Confirm approve booking", review);
                var coach = await staffClient.PostAsync("/BookingReview/Decide/" + record.Id, new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = Csrf(review),
                    ["expectedRevision"] = record.Revision.ToString(),
                    ["decision"] = "coach"
                }));
                Assert.Equal(HttpStatusCode.Redirect, coach.StatusCode);
                review = await staffClient.GetStringAsync(coach.Headers.Location);
            }
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync($"/staff/reservations/{record.Id}/actions")).StatusCode);
            var quickActions = await staffClient.GetStringAsync($"/staff/reservations/{record.Id}/actions");
            Assert.DoesNotContain("<html", quickActions);
            Assert.Contains("name=\"expectedRevision\"", quickActions);
            Assert.Contains("Confirm approve booking", quickActions);
            Assert.Contains("Confirm reject booking", quickActions);
            Assert.Equal("Pending", (await service.GetStaffAsync(record.Id, default))!.Status);
            var decisionFields = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Csrf(review),
                ["expectedRevision"] = Regex.Match(review, "name=\"expectedRevision\"[^>]*value=\"([^\"]+)\"").Groups[1].Value,
                ["decision"] = decision,
                ["reason"] = decision == "reject" ? "Venue cannot accommodate this request." : "",
                ["fromQueue"] = "true"
            };
            if (decision == "approve")
            {
                decisionFields["participants[0].ResourceId"] = record.ResourceIds[0];
                decisionFields["participants[0].Players"] = "1";
                decisionFields["participants[0].NonPlayers"] = (record.Attendees - 1).ToString();
            }
            var decided = await staffClient.PostAsync("/BookingReview/Decide/" + record.Id, new FormUrlEncodedContent(decisionFields));
            Assert.True(decided.StatusCode == HttpStatusCode.Redirect, (await decided.Content.ReadAsStringAsync())[..Math.Min(1200, (await decided.Content.ReadAsStringAsync()).Length)]);
            var destination = decided.Headers.Location!.ToString();
            Assert.Contains("fromQueue=True", destination, StringComparison.OrdinalIgnoreCase);
            var feedback = await staffClient.GetStringAsync(destination);
            Assert.Contains("data-toast-seed data-kind=\"success\"", feedback);
            Assert.Contains(decision == "approve" ? ">Booking approved<" : ">Booking rejected<", feedback);
            Assert.DoesNotContain("data-toast-seed", await staffClient.GetStringAsync(destination));
            var stale = await staffClient.PostAsync("/BookingReview/Decide/" + record.Id, new FormUrlEncodedContent(decisionFields));
            Assert.Equal(HttpStatusCode.Redirect, stale.StatusCode);
            Assert.Contains("data-toast-seed data-kind=\"warning\"", await staffClient.GetStringAsync(stale.Headers.Location!.ToString()));
            var updated = (await service.GetStaffAsync(record.Id, default))!;
            Assert.Equal(expected, updated.Status);
            Assert.Contains(expected, await guest.GetStringAsync(link));
            Assert.Contains(updated.History, x => x.Status == expected && x.Actor == staff.Id);
            Assert.Equal(1, await context.Database.GetCollection<OutboxRecord>("outbox").CountDocumentsAsync(x => x.ReservationId == record.Id && x.Subject == expected));
            if (decision == "approve")
            {
                var page = await guest.GetStringAsync(link.Replace("/Confirmation/", "/Status/", StringComparison.Ordinal));
                var token = WebUtility.UrlDecode(link.Split("token=")[1]);
                var cancellation = await guest.PostAsync("/Reservations/RequestCancellation/" + record.Id, new FormUrlEncodedContent(new Dictionary<string, string>
                { ["__RequestVerificationToken"] = Csrf(page), ["token"] = token }));
                Assert.Equal(HttpStatusCode.Redirect, cancellation.StatusCode);
                updated = (await service.GetStaffAsync(record.Id, default))!;
                Assert.False(updated.CancellationRequested);
                Assert.Equal("Cancelled", updated.Status);
                Assert.Contains("Cancelled", await guest.GetStringAsync(link));
            }
            Assert.True(await BayAvailable());
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostedDemoShowsPaidDepositInAccountTransactions(bool productionStyle)
    {
        var database = "hih_demo_" + Guid.NewGuid().ToString("N");
        var keys = Path.Combine(Path.GetTempPath(), database);
        const string keySetting = "DataProtection__KeyDirectory";
        var previousKeys = Environment.GetEnvironmentVariable(keySetting);
        Environment.SetEnvironmentVariable(keySetting, keys);
        await using var factory = Factory(database, environment: productionStyle ? "Production" : "Demo").WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ReservationPolicy:ReservationDepositsEnabled"] = "true",
                ["ReservationPolicy:PreviewDepositsEnabled"] = (!productionStyle).ToString(),
                ["ReservationPolicy:DemoDepositCheckoutEnabled"] = productionStyle.ToString()
            })));
        IServiceScope scope;
        try { scope = factory.Services.CreateScope(); }
        finally { Environment.SetEnvironmentVariable(keySetting, previousKeys); }
        using var scopeLifetime = scope;
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            await context.Database.GetCollection<ServiceCatalogRecord>("service_catalog").UpdateOneAsync(x => x.Id == "Regular",
                Builders<ServiceCatalogRecord>.Update.Set(x => x.DepositType, "Peso").Set(x => x.DepositValue, 240m));
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var customer = new AccountUser { Email = "demo-customer@example.test", EmailConfirmed = true };
            const string password = "TestingPassword123!";
            Assert.True((await users.CreateAsync(customer, password)).Succeeded);
            using var client = Client(factory);
            var login = await client.GetStringAsync("/account/sign-in");
            using var signedIn = await client.PostAsync("/account/sign-in", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Csrf(login),
                ["Email"] = customer.Email,
                ["Password"] = password
            }));
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
            var form = Form(await client.GetStringAsync("/Reservations/Create?service=Regular"));
            var quote = await client.GetFromJsonAsync<JsonElement>(
                $"/Reservations/RentalQuote?service=Regular&date={form["Date"]}&startTime=14:00&durationMinutes=60");
            form["QuoteKey"] = quote.GetProperty("quoteKey").GetString()!;
            using var booked = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            var location = booked.Headers.Location;
            Assert.Contains("/Reservations/Checkout/", location?.ToString());
            var checkout = await client.GetStringAsync(location);
            Assert.Contains("Proceed to payment", checkout);
            Assert.Contains(productionStyle ? "Demo payment</p>" : "Payment preview</p>", checkout);
            using var paid = await client.PostAsync(location, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Csrf(checkout)
            }));
            var confirmation = WebUtility.HtmlDecode(await client.GetStringAsync(paid.Headers.Location));
            Assert.Contains("Confirmed", confirmation);
            Assert.Contains("Deposit paid · Demo", confirmation);
            var transactions = WebUtility.HtmlDecode(await client.GetStringAsync("/transactions?payment=DemoDepositPaid"));
            Assert.Contains("Deposit paid · Demo", transactions);
            Assert.Contains("₱240.00", transactions);
            var stored = await context.Database.GetCollection<ReservationRecord>("reservations")
                .Find(x => x.AccountId == customer.Id).SingleAsync();
            Assert.Null(stored.PosDeposit);
            Assert.Equal(productionStyle, stored.DemoDepositCheckout);

            var bookingDetails = await client.GetStringAsync("/Reservations/Details/" + stored.Id);
            using var cancellation = await client.PostAsync("/Reservations/RequestCancellation/" + stored.Id,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = Csrf(bookingDetails),
                    ["reason"] = "Demo cancellation"
                }));
            Assert.Equal(HttpStatusCode.Redirect, cancellation.StatusCode);
            var details = WebUtility.HtmlDecode(await client.GetStringAsync(cancellation.Headers.Location));
            Assert.Contains("Deposit refunded · Demo", details);
            Assert.Contains("Amount refunded", details);
            var refund = WebUtility.HtmlDecode(await client.GetStringAsync("/transactions?payment=DemoDepositRefunded"));
            Assert.Contains("Deposit refunded · Demo", refund);
            Assert.Contains("Amount refunded · ₱240.00", refund);
            Assert.Contains("Refund recorded", refund);
            Assert.Contains(stored.Reference, refund);

            var store = scope.ServiceProvider.GetRequiredService<ReservationPersistence>();
            Assert.True(await store.TransitionAsync(stored.Id, "request-cancellation", "Customer", TestNow.UtcDateTime, [], default));
            var cancelled = await store.ByIdAsync(stored.Id, default);
            Assert.Single(cancelled!.History, entry => entry.EventType == "ReservationCancelled");
            Assert.Null(cancelled.PosDepositRefund);
            Assert.Equal(productionStyle, cancelled.PosCancellation is not null);

            var records = context.Database.GetCollection<ReservationRecord>("reservations");
            async Task<ReservationRecord> AddScenario(string service, string status, bool depositPaid)
            {
                var sample = new ReservationRecord
                {
                    AccountId = customer.Id,
                    CustomerAccountId = customer.Id,
                    Email = customer.Email!,
                    Reference = "HIH-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
                    IdempotencyKey = Guid.NewGuid().ToString("N"),
                    SubmissionHash = "demo-refund-scenario",
                    Service = service,
                    Status = status,
                    ResourceIds = ["bay-2"],
                    Attendees = 1,
                    CreatedUtc = stored.CreatedUtc,
                    StartUtc = stored.StartUtc,
                    EndUtc = stored.EndUtc,
                    ReviewDeadlineUtc = stored.ReviewDeadlineUtc,
                    DepositDeadlineUtc = stored.DepositDeadlineUtc,
                    DepositAmount = 240m,
                    PaymentStatus = depositPaid ? "DepositReceived" : "AwaitingDeposit",
                    History = depositPaid ? stored.History : []
                };
                await records.InsertOneAsync(sample);
                return sample;
            }

            var wholeShop = await AddScenario("WholeShop", "Confirmed", true);
            Assert.True(await store.TransitionAsync(wholeShop.Id, "request-cancellation", "Customer", TestNow.UtcDateTime, [], default));
            var requested = WebUtility.HtmlDecode(await client.GetStringAsync("/Reservations/Details/" + wholeShop.Id));
            Assert.Contains("Deposit paid · Demo", requested);
            Assert.DoesNotContain("Amount refunded", requested);
            Assert.True(await store.TransitionAsync(wholeShop.Id, "cancel", "Staff", TestNow.UtcDateTime, [], default));
            Assert.Contains("Deposit refunded · Demo", WebUtility.HtmlDecode(await client.GetStringAsync("/Reservations/Details/" + wholeShop.Id)));

            var noShow = await AddScenario("Regular", "No-show", true);
            var noShowDetails = WebUtility.HtmlDecode(await client.GetStringAsync("/Reservations/Details/" + noShow.Id));
            Assert.Contains("Deposit retained · Demo", noShowDetails);
            Assert.DoesNotContain("Amount refunded", noShowDetails);

            var unpaid = await AddScenario("Regular", "Pending", false);
            var existingCheckout = await client.GetStringAsync("/Reservations/Checkout/" + unpaid.Id);
            if (productionStyle) { Assert.DoesNotContain("Proceed to payment", existingCheckout); }
            Assert.True(await store.TransitionAsync(unpaid.Id, "request-cancellation", "Customer", TestNow.UtcDateTime, [], default));
            var unpaidDetails = WebUtility.HtmlDecode(await client.GetStringAsync("/Reservations/Details/" + unpaid.Id));
            Assert.DoesNotContain("Deposit refunded · Demo", unpaidDetails);
            Assert.DoesNotContain("Amount refunded", unpaidDetails);
        }
        finally
        {
            await context.Client.DropDatabaseAsync(database);
            if (Directory.Exists(keys)) { Directory.Delete(keys, recursive: true); }
        }
    }

    [Fact]
    public async Task VerifiedCustomerSkipsCodeAndCanOnlySeeOwnBookings()
    {
        var database = "hih_staff_flow_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var customer = new AccountUser { Email = "customer@example.test", EmailConfirmed = true };
            Assert.True((await users.CreateAsync(customer, "TestingPassword123!")).Succeeded);
            using var client = Client(factory);
            var login = await client.GetStringAsync("/account/sign-in");
            var signedIn = await client.PostAsync("/account/sign-in", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(login), ["Email"] = customer.Email, ["Password"] = "TestingPassword123!" }));
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
            var bookingPage = await client.GetStringAsync("/Reservations/Create"); Assert.DoesNotContain("Send verification code", bookingPage);
            var form = Form(bookingPage); form["Email"] = "attacker@example.test";
            var submitted = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form)); Assert.Equal(HttpStatusCode.Redirect, submitted.StatusCode);
            var saved = await context.Database.GetCollection<ReservationRecord>("reservations").Find(FilterDefinition<ReservationRecord>.Empty).SingleAsync();
            Assert.Equal(customer.Id, saved.AccountId); Assert.Null(saved.EmailVerificationId);
            Assert.Equal(customer.Email, saved.Email); Assert.Equal("", (await users.FindByIdAsync(customer.Id))!.FirstName);
            var prefilled = await client.GetStringAsync("/Reservations/Create");
            Assert.Contains("value=\"Guest\"", prefilled); Assert.Contains("value=\"Player\"", prefilled); Assert.Contains("value=\"09123456789\"", prefilled);
            var mine = await client.GetStringAsync("/Reservations"); Assert.Contains(saved.Reference, mine); Assert.Contains("Upcoming", mine);
            await context.Database.GetCollection<ReservationRecord>("reservations").InsertOneAsync(new ReservationRecord { AccountId = "another-owner", Email = "another@example.test", Reference = "PRIVATE-OTHER", Service = "Regular", ResourceIds = ["bay-3"], Attendees = 1, CreatedUtc = TestNow.UtcDateTime, ReviewDeadlineUtc = TestNow.UtcDateTime.AddMinutes(30), IdempotencyKey = "private", SubmissionHash = "private", StartUtc = TestNow.UtcDateTime.AddDays(2), EndUtc = TestNow.UtcDateTime.AddDays(2).AddHours(1) });
            Assert.DoesNotContain("PRIVATE-OTHER", await client.GetStringAsync("/Reservations"));
            Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/staff/review/Details/" + saved.Id)).StatusCode);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task AvailabilityRejectsPastStartAndShortReviewLead()
    {
        var database = "hih_past_times_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var client = Client(factory); var date = TestNow.ToString("yyyy-MM-dd");
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/Reservations/CheckAvailability?date={date}&startTime=11:00&durationMinutes=60&service=Regular")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/Reservations/CheckAvailability?date={date}&startTime=12:30&durationMinutes=60&service=VIP")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Reservations/CheckAvailability?date={date}&startTime=12:30&durationMinutes=60&service=Regular")).StatusCode);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task VipUpgradeKeepsTheRegularQuoteAndShowsTheAgreedPriceOnGuestPages()
    {
        var database = $"hih_vip_price_{Guid.NewGuid():N}";
        using var certificate = StaffPinAccessTests.DesktopCertificate(TestNow);
        await using var baseFactory = Factory(database);
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StaffPin:Enabled"] = "true",
                ["StaffPin:Host"] = "localhost",
                ["StaffPin:Pepper"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["StaffPin:DesktopFingerprints:0"] = certificate.GetCertHashString(HashAlgorithmName.SHA256)
            }))
            .ConfigureServices(services => services.AddSingleton<IStartupFilter>(new StaffPinAccessTests.DesktopTlsFixture(certificate))));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            await new Migration_013_ReservationAttendance().UpAsync(context.Database, default);
            await new Migration_015_ScheduleChanges().UpAsync(context.Database, default);
            using var guest = Client(factory);
            using var submitted = await Verify(guest, context, scope.ServiceProvider, Form(await guest.GetStringAsync("/Reservations/Create")));
            var link = submitted.Headers.Location!.ToString();
            var bookings = context.Database.GetCollection<ReservationRecord>("reservations");
            var original = await bookings.Find(FilterDefinition<ReservationRecord>.Empty).SingleAsync();
            Assert.NotNull(original.RentalTotal);
            await bookings.UpdateOneAsync(x => x.Id == original.Id, Builders<ReservationRecord>.Update.Set(x => x.Status, "Confirmed"));

            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var staff = new AccountUser { Email = "vip-upgrade@example.test", EmailConfirmed = true, Roles = ["Staff"] };
            Assert.True((await users.CreateAsync(staff, "TestingPassword123!")).Succeeded);
            staff.Roles = ["Staff"];
            Assert.True((await users.UpdateAsync(staff)).Succeeded);
            using var staffClient = Client(factory);
            await SignInStaffAsync(staffClient, staff.Email, scope.ServiceProvider);
            var workspace = await staffClient.GetStringAsync("/staff");
            var localStart = TimeZoneInfo.ConvertTimeFromUtc(original.StartUtc, ReservationRules.Manila);
            var command = Guid.NewGuid().ToString("N");
            var fields = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Csrf(workspace),
                ["revision"] = "0",
                ["commandId"] = command,
                ["date"] = $"{localStart:yyyy-MM-dd}",
                ["startTime"] = $"{localStart:HH:mm}",
                ["resourceId"] = "vip-7",
                ["sourceResourceId"] = "bay-2",
                ["confirmVipUpgrade"] = "true"
            };
            var moveUrl = $"/staff/reservations/{original.Id}/move";
            using var missingPrice = await staffClient.PostAsync(moveUrl, new FormUrlEncodedContent(fields));
            Assert.Equal(HttpStatusCode.Conflict, missingPrice.StatusCode);
            Assert.Equal("Regular", (await bookings.Find(x => x.Id == original.Id).SingleAsync()).Service);
            fields["agreedVipPrice"] = "1250.50";
            using var moved = await staffClient.PostAsync(moveUrl, new FormUrlEncodedContent(fields));
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
            var upgraded = await bookings.Find(x => x.Id == original.Id).SingleAsync();
            Assert.Equal("VIP", upgraded.Service);
            Assert.Equal(original.RentalTotal, upgraded.RentalTotal);
            Assert.Equal(1250.50m, Assert.Single(upgraded.History, entry => entry.CommandId == command).AgreedVipPrice);

            foreach (var path in new[] { link, link.Replace("/Confirmation/", "/Status/", StringComparison.Ordinal) })
            {
                var page = WebUtility.HtmlDecode(await guest.GetStringAsync(path));
                Assert.Contains("Agreed VIP price", page);
                Assert.Contains("₱1,250.50", page);
                Assert.Contains("Original Regular quote", page);
            }
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task AvailabilityReleasesExpiredHoldsWithoutProcessingLifecycleWrites()
    {
        var database = $"hih_readonly_availability_{Guid.NewGuid():N}";
        await using var baseFactory = Factory(database);
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            var worker = services.Single(service => service.ImplementationType == typeof(NotificationWorker));
            services.Remove(worker);
        }));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            var now = TestNow.UtcDateTime;
            var start = now.Date.AddDays(1).AddHours(7);
            ReservationRecord Hold(string service, string bay, DateTime deadline) => new()
            {
                AccountId = "guest:" + bay,
                Reference = "HIH-" + bay,
                Email = "guest@example.test",
                IdempotencyKey = bay,
                SubmissionHash = bay,
                Service = service,
                PolicyVersion = 2,
                StartUtc = start,
                EndUtc = start.AddHours(6),
                Attendees = 1,
                ResourceIds = [bay],
                CreatedUtc = now.AddHours(-1),
                ReviewDeadlineUtc = deadline
            };
            var regular = Hold("Regular", "bay-2", now);
            var rental = Hold("WholeShop", "vip-7", now);
            var active = Hold("Regular", "bay-3", now.AddMinutes(1));
            active.StartUtc = start.AddHours(-1);
            active.EndUtc = start;
            var records = context.Database.GetCollection<ReservationRecord>("reservations");
            await records.InsertManyAsync([regular, rental, active]);

            using var client = Client(factory);
            var date = start.AddHours(8);
            using var day = JsonDocument.Parse(await client.GetStringAsync($"/Reservations/BayDay?date={date:yyyy-MM-dd}&service=Regular"));
            var bays = day.RootElement.GetProperty("900").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Contains("bay-2", bays);
            Assert.DoesNotContain(day.RootElement.GetProperty("840").EnumerateArray(), x => x.GetString() == "bay-3");
            foreach (var (service, bay) in new[] { ("Regular", "bay-2"), ("VIP", "vip-7") })
            {
                using var slot = JsonDocument.Parse(await client.GetStringAsync($"/Reservations/CheckAvailability?date={date:yyyy-MM-dd}&startTime=15:00&durationMinutes=60&service={service}"));
                var available = Assert.Single(slot.RootElement.EnumerateArray(), x => x.GetProperty("resource").GetProperty("id").GetString() == bay);
                Assert.True(available.GetProperty("available").GetBoolean());
            }
            using var calendar = JsonDocument.Parse(await client.GetStringAsync($"/Reservations/WholeShopCalendar?year={date.Year}&month={date.Month}"));
            var dayEntry = Assert.Single(calendar.RootElement.EnumerateArray(), x => x.GetProperty("date").GetString() == $"{date:yyyy-MM-dd}");
            Assert.True(Assert.Single(dayEntry.GetProperty("sessions").EnumerateArray(), x => x.GetProperty("startMinute").GetInt32() == 900).GetProperty("available").GetBoolean());
            var saved = await records.Find(FilterDefinition<ReservationRecord>.Empty).ToListAsync();
            Assert.All(saved, x => { Assert.Equal("Pending", x.Status); Assert.Empty(x.History); Assert.Equal(0, x.Revision); });
            Assert.False(await context.Database.GetCollection<OutboxRecord>("outbox").Find(FilterDefinition<OutboxRecord>.Empty).AnyAsync());
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task CalendarAndSubmissionUseNextStaffOpeningWhenCoverageEndsBeforeVenueClosing()
    {
        var database = $"hih_review_calendar_{Guid.NewGuid():N}";
        await using var baseFactory = Factory(database);
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ReservationPolicy:ReviewEnd"] = "12:00:00" })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            using var client = Client(factory);
            var today = DateOnly.FromDateTime(TestNow.AddHours(8).DateTime);
            var tomorrow = today.AddDays(1);
            var openingHour = tomorrow.DayOfWeek == DayOfWeek.Monday ? 11 : 10;
            var earliestStart = new TimeOnly(openingHour, 30);
            var todayPath = $"date={today:yyyy-MM-dd}&service=Regular";
            var tomorrowPath = $"date={tomorrow:yyyy-MM-dd}&service=Regular";

            using var todaySlots = JsonDocument.Parse(await client.GetStringAsync($"/Reservations/BayDay?{todayPath}"));
            Assert.Equal(0, todaySlots.RootElement.GetProperty("840").GetArrayLength());
            using var tomorrowSlots = JsonDocument.Parse(await client.GetStringAsync($"/Reservations/BayDay?{tomorrowPath}"));
            Assert.Equal(0, tomorrowSlots.RootElement.GetProperty((openingHour * 60).ToString()).GetArrayLength());
            Assert.True(tomorrowSlots.RootElement.GetProperty((openingHour * 60 + 30).ToString()).GetArrayLength() > 0);
            using var unavailable = await client.GetAsync($"/Reservations/CheckAvailability?{todayPath}&startTime=14:00&durationMinutes=60");
            Assert.Equal(HttpStatusCode.BadRequest, unavailable.StatusCode);
            using var available = await client.GetAsync($"/Reservations/CheckAvailability?{tomorrowPath}&startTime={earliestStart:HH\\:mm}&durationMinutes=60");
            Assert.Equal(HttpStatusCode.OK, available.StatusCode);

            var page = await client.GetStringAsync("/Reservations/Create");
            var windows = WebUtility.HtmlDecode(Regex.Match(page, "data-review-windows=\"([^\"]+)\"").Groups[1].Value);
            using var deadlines = JsonDocument.Parse(windows);
            Assert.Equal(tomorrow.ToDateTime(earliestStart, DateTimeKind.Utc).AddHours(-8), deadlines.RootElement.GetProperty("regular").GetDateTime());
            var form = Form(page);
            form["Date"] = $"{today:yyyy-MM-dd}";
            using var rejected = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            Assert.Contains("Choose a session after the staff review window finishes.", await rejected.Content.ReadAsStringAsync());

            form["Date"] = $"{tomorrow:yyyy-MM-dd}";
            form["StartTime"] = $"{earliestStart:HH\\:mm}";
            using var accepted = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal("/Reservations/Verify", accepted.Headers.Location?.ToString());
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task ConflictDuringVerificationKeepsDraftEditable()
    {
        var database = "hih_conflict_draft_" + Guid.NewGuid().ToString("N"); await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context); using var client = Client(factory); var form = Form(await client.GetStringAsync("/Reservations/Create"));
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form))).StatusCode);
            var page = await client.GetStringAsync("/Reservations/Verify");
            var email = await context.Database.GetCollection<OutboxRecord>("outbox").Find(x => x.Subject == "Your booking verification code").SingleAsync();
            var plain = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("BookingEmail").Unprotect(email.Body[10..]); var code = Regex.Match(plain, "[0-9]{6}").Value;
            var (start, end) = ReservationRules.Interval(DateOnly.Parse(form["Date"]), new TimeOnly(14, 0), 60);
            await scope.ServiceProvider.GetRequiredService<ReservationPersistence>().InsertAsync(new ReservationRecord { AccountId = "another", Email = "another@example.test", Reference = "CONFLICT-OTHER", Attendees = 1, CreatedUtc = TestNow.UtcDateTime, IdempotencyKey = "other", SubmissionHash = "other", Service = "Regular", ResourceIds = ["bay-2"], StartUtc = start, EndUtc = end, ReviewDeadlineUtc = TestNow.UtcDateTime.AddHours(1) }, default);
            var conflict = await client.PostAsync("/Reservations/Verify", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Csrf(page), ["code"] = code }));
            Assert.Equal(HttpStatusCode.OK, conflict.StatusCode);
            var conflictPage = await conflict.Content.ReadAsStringAsync();
            Assert.Contains("Back to booking", conflictPage);
            Assert.Contains("class=\"booking-conflict\"", conflictPage);
            Assert.Contains("Choose another time or bay", conflictPage);
            Assert.Contains("data-toast-seed data-kind=\"warning\"", conflictPage);
            var edited = await client.GetStringAsync("/Reservations/Create?editDraft=true"); Assert.Contains("value=\"Guest\"", edited); Assert.Contains("value=\"09123456789\"", edited);
            form["__RequestVerificationToken"] = Csrf(edited);
            using var staleSubmission = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            var stalePage = await staleSubmission.Content.ReadAsStringAsync();
            Assert.Contains("data-booking-conflict-recover", stalePage);
            Assert.Contains("data-toast-seed data-kind=\"warning\"", stalePage);
            form["__RequestVerificationToken"] = Csrf(edited); form["ResourceIds"] = "bay-3";
            var submitted = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form)); Assert.Equal(HttpStatusCode.Redirect, submitted.StatusCode);
            Assert.Contains("/Reservations/Confirmation/", submitted.Headers.Location!.ToString());
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task VerifiedGuestSeesBookingLimitWarningAndKeepsTheirDraft()
    {
        var database = "hih_guest_booking_limit_" + Guid.NewGuid().ToString("N");
        await using var factory = Factory(database, bookingLimits: true);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await Seed(context);
            using var client = Client(factory);
            var form = Form(await client.GetStringAsync("/Reservations/Create"));
            var (start, end) = ReservationRules.Interval(DateOnly.Parse(form["Date"]), new TimeOnly(14, 0), 60);
            await scope.ServiceProvider.GetRequiredService<ReservationPersistence>().InsertAsync(new ReservationRecord
            {
                AccountId = "existing-account",
                Email = form["Email"],
                Reference = "HIH-EXISTING",
                Status = "Confirmed",
                Attendees = 1,
                CreatedUtc = TestNow.UtcDateTime,
                IdempotencyKey = "existing",
                SubmissionHash = "existing",
                Service = "Regular",
                ResourceIds = ["bay-3"],
                StartUtc = start,
                EndUtc = end,
                ReviewDeadlineUtc = TestNow.UtcDateTime.AddMinutes(30)
            }, default, verifiedEmail: form["Email"]);
            using var submitted = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal("/Reservations/Verify", submitted.Headers.Location?.ToString());

            var page = await client.GetStringAsync("/Reservations/Verify");
            var email = await context.Database.GetCollection<OutboxRecord>("outbox")
                .Find(x => x.Subject == "Your booking verification code").SingleAsync();
            var plaintext = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("BookingEmail").Unprotect(email.Body[10..]);
            using var response = await client.PostAsync("/Reservations/Verify", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Csrf(page),
                ["code"] = Regex.Match(plaintext, "[0-9]{6}").Value
            }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var warning = await response.Content.ReadAsStringAsync();
            Assert.Contains("This time overlaps one of your active reservations.", warning);
            Assert.Contains("Find my reservations", warning);
            Assert.Contains("data-toast-seed data-kind=\"warning\"", warning);
            Assert.Contains("value=\"Guest\"", await client.GetStringAsync("/Reservations/Create?editDraft=true"));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task DatabaseOutagePreservesBookingDetailsAndOriginalSubmissionKey()
    {
        var database = "hih_recovery_" + Guid.NewGuid().ToString("N");
        await using var factory = Factory(database).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            var worker = services.FirstOrDefault(x => x.ImplementationType == typeof(NotificationWorker));
            if (worker != null) { services.Remove(worker); }
            services.AddSingleton<SwitchableContext>(provider => new SwitchableContext(new MongoDbContext(provider.GetRequiredService<IOptions<MongoDbOptions>>())));
            services.AddSingleton<IMongoDbContext>(provider => provider.GetRequiredService<SwitchableContext>());
        }));
        using var scope = factory.Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<SwitchableContext>();
        try
        {
            await Seed(context); using var client = Client(factory); var form = Form(await client.GetStringAsync("/Reservations/Create")); context.Offline = true;
            var failed = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode); var body = await failed.Content.ReadAsStringAsync(); Assert.Contains("Try again", body); Assert.DoesNotContain("sensitive database details", body);
            context.Offline = false; context.FailOnRead = context.Reads + 2;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/Reservations/Create?recover=true")).StatusCode);
            context.FailOnRead = null; var restored = await client.GetStringAsync("/Reservations/Create?recover=true");
            Assert.Contains("value=\"Guest\"", restored); Assert.Contains("value=\"09123456789\"", restored); Assert.Contains(form["IdempotencyKey"], restored); Assert.Contains("restored", restored);
        }
        finally { context.Offline = false; await context.Client.DropDatabaseAsync(database); }
    }
    [Fact]
    public async Task SimulatedCheckoutIsUnavailableOutsideDevelopmentOrDemo()
    {
        await using var factory = Factory("unused_checkout_test", "Testing"); using var client = Client(factory);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Reservations/Checkout/any")).StatusCode);
    }
}
