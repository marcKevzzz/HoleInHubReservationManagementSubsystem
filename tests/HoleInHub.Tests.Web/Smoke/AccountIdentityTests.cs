using System.Net;
using System.Text.RegularExpressions;
using HoleInHub.Business.Reservations;
using HoleInHub.Data.Context;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Data.Reservations;
using HoleInHub.Web.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

[Trait("Category", "Integration")]
public sealed class AccountIdentityTests
{
    [Theory]
    [InlineData("Customer", 0)]
    [InlineData("Customer", 2)]
    [InlineData("Admin", 0)]
    [InlineData("Admin", 1)]
    public async Task SignInShowsTheRelevantUnreadInboxOrWelcome(string role, int unread)
    {
        var database = $"test_sign_in_notice_{Guid.NewGuid():N}";
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                ["MongoDb:DatabaseName"] = database,
                ["MongoDb:ReplicaSetName"] = "rs0"
            })));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
        const string password = "GoodPassword123!";
        var user = new AccountUser { Email = "notices@example.test", EmailConfirmed = true, FirstName = "Test", LastName = "Player" };
        var now = DateTime.UtcNow;
        try
        {
            Assert.True((await users.CreateAsync(user, password)).Succeeded);
            if (role == "Admin")
            {
                user.Roles = [role];
                Assert.True((await users.UpdateAsync(user)).Succeeded);
                if (unread > 0)
                {
                    await context.Database.GetCollection<OutboxRecord>("outbox").InsertOneAsync(new()
                    {
                        Id = "delivery",
                        Recipient = user.Email,
                        DueUtc = now,
                        SentUtc = now
                    });
                }
            }
            await context.Database.GetCollection<ReservationRecord>("reservations").InsertManyAsync([
                new()
                {
                    Id = "owned", AccountId = user.Id, Reference = "OWNED",
                    History = Enumerable.Range(0, role == "Customer" ? unread + 1 : 2)
                        .Select(i => new HistoryRecord { AtUtc = now.AddMinutes(-i), EventType = "SubmissionCreated" }).ToList(),
                    CustomerReadHistory = [0]
                },
                new() { Id = "other", AccountId = "someone-else", History = [new() { AtUtc = now, EventType = "SubmissionCreated" }] }
            ]);
            var form = await client.GetStringAsync("/account/sign-in");
            var token = WebUtility.HtmlDecode(Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            using var response = await client.PostAsync("/account/sign-in", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["Email"] = user.Email,
                ["Password"] = password,
                ["ReturnUrl"] = "/"
            }));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/", response.Headers.Location?.OriginalString);
            var landing = await client.GetStringAsync("/");
            var toast = Assert.Single(Regex.Matches(landing, """(?s)<div class="toast-seed".*?</div>""")).Value;
            if (unread == 0)
            {
                Assert.Contains("Welcome back, Test Player", toast);
                Assert.DoesNotContain("data-toast-action", toast);
            }
            else
            {
                Assert.Contains(unread == 1 ? "You have 1 unread notification" : $"You have {unread} unread notifications", toast);
                Assert.Contains(role == "Admin" ? "href=\"/admin/notifications\"" : "href=\"/notifications\"", toast);
                Assert.Contains("aria-label=\"View notifications\"", toast);
            }
            Assert.DoesNotContain("class=\"toast-seed\"", await client.GetStringAsync("/"));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task VerificationResetLockoutAndRolesUsePersistedIdentity()
    {
        var databaseName = $"holeinhub_accounts_test_{Guid.NewGuid():N}";
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                ["MongoDb:DatabaseName"] = databaseName,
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
            var user = new AccountUser { Email = "player@example.com", Roles = ["Administrator"], FirstName = "Account", LastName = "Player", Phone = "09123456789" };
            Assert.True((await users.CreateAsync(user, "GoodPassword123!")).Succeeded);
            Assert.Equal(["Customer"], await users.GetRolesAsync(user));
            Assert.False(await users.IsEmailConfirmedAsync(user));
            Assert.True(await users.CheckPasswordAsync(user, "GoodPassword123!"));
            Assert.False(await users.CheckPasswordAsync(user, "IncorrectPassword!"));
            Assert.True(await scope.ServiceProvider.GetRequiredService<SignInManager<AccountUser>>().CanSignInAsync(user));
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            var signInPage = await client.GetStringAsync("/account/sign-in");
            var csrf = WebUtility.HtmlDecode(Regex.Match(signInPage, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            Assert.NotEmpty(csrf);
            var signedIn = await client.PostAsync("/account/sign-in", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrf,
                ["Email"] = user.Email,
                ["Password"] = "GoodPassword123!",
                ["ReturnUrl"] = "/Reservations/Create"
            }));
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
            var booking = await client.GetStringAsync("/Reservations/Create");
            Assert.Contains("value=\"Account\"", booking); Assert.Contains("value=\"Player\"", booking); Assert.Contains("value=\"09123456789\"", booking);
            Assert.Contains("id=\"booking-verify-required\"", booking);
            Assert.DoesNotContain("id=\"booking-auth-dialog\"", booking);
            Assert.DoesNotContain("id=\"booking-submit\"", booking);
            csrf = WebUtility.HtmlDecode(Regex.Match(booking, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            var blocked = await client.PostAsync("/Reservations/Create", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrf,
                ["Service"] = "Regular",
                ["Date"] = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd"),
                ["StartTime"] = "11:00",
                ["DurationMinutes"] = "60",
                ["ResourceIds"] = "bay-1",
                ["FirstName"] = "Test",
                ["LastName"] = "Player",
                ["Phone"] = "09000000000",
                ["ContactBirthdate"] = "1990-01-01",
                ["ContactAddress"] = "Quezon City",
                ["Attendees"] = "1",
                ["IdempotencyKey"] = Guid.NewGuid().ToString("N")
            }));
            Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
            Assert.Contains("Verify your email before submitting a reservation.", await blocked.Content.ReadAsStringAsync());
            Assert.Empty((await scope.ServiceProvider.GetRequiredService<ReservationService>().GetOwnedHistoryAsync(user.Id, null, 1, CancellationToken.None)).Items);
            var tokenOptions = scope.ServiceProvider.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value;
            tokenOptions.TokenLifespan = TimeSpan.FromSeconds(-1);
            var expiredToken = await users.GenerateEmailConfirmationTokenAsync(user);
            Assert.False((await users.ConfirmEmailAsync(user, expiredToken)).Succeeded);
            tokenOptions.TokenLifespan = TimeSpan.FromHours(2);
            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            Assert.False((await users.ConfirmEmailAsync(user, token + "invalid")).Succeeded);
            var encoded = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(token));
            var verified = await client.GetStringAsync($"/account/verify-email?userId={user.Id}&token={encoded}");
            Assert.Contains("Your email is verified.", verified);
            Assert.Contains("id=\"booking-submit\"", await client.GetStringAsync("/Reservations/Create"));
            user = (await users.FindByIdAsync(user.Id))!;
            var principal = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<AccountUser>>().CreateAsync(user);
            Assert.True(principal.HasClaim("email_verified", "true"));
            Assert.True(principal.IsInRole("Customer"));
            Assert.False(principal.IsInRole("Administrator"));
            var reset = await users.GeneratePasswordResetTokenAsync(user);
            Assert.True((await users.ResetPasswordAsync(user, reset, "DifferentPassword456!")).Succeeded);
            Assert.False((await users.ResetPasswordAsync(user, reset, "ThirdPassword789!")).Succeeded);
            Assert.False(await users.CheckPasswordAsync(user, "GoodPassword123!"));
            Assert.True(await users.CheckPasswordAsync(user, "DifferentPassword456!"));
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<AccountUser>>();
            using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            var form = await anonymous.GetStringAsync("/account/sign-in");
            var credentials = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(Regex.Match(form,
                    "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value),
                ["Email"] = user.Email,
                ["Password"] = "IncorrectPassword!"
            };
            for (var i = 0; i < 2; i++)
            {
                using var failed = await anonymous.PostAsync("/account/sign-in", new FormUrlEncodedContent(credentials));
                Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
            }
            var beforeLockout = DateTimeOffset.UtcNow;
            using var locked = await anonymous.PostAsync("/account/sign-in", new FormUrlEncodedContent(credentials));
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.InRange(locked.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
            var lockoutPage = await locked.Content.ReadAsStringAsync();
            Assert.Contains("data-sign-in-pause=", lockoutPage);
            Assert.Matches("<button[^>]*type=\"submit\"[^>]*disabled[^>]*>Sign in</button>", lockoutPage);
            Assert.Contains("aria-describedby=\"Password-error sign-in-pause\"", lockoutPage);
            Assert.Matches("id=\"Password-error\"[^>]*></span>\\s*<span id=\"sign-in-pause\"", lockoutPage);
            Assert.Contains("Sign-in temporarily locked", lockoutPage);
            Assert.Contains("data-toast-seed", lockoutPage);
            Assert.Contains("data-auto-dismiss=\"true\"", lockoutPage);
            var restored = await users.FindByEmailAsync("PLAYER@example.com");
            Assert.NotNull(restored);
            Assert.True(restored.EmailConfirmed);
            Assert.True(await users.IsLockedOutAsync(restored));
            Assert.InRange(restored.LockoutEnd!.Value, beforeLockout.AddSeconds(59), DateTimeOffset.UtcNow.AddMinutes(1));
            Assert.True((await signIn.CheckPasswordSignInAsync(restored, "DifferentPassword456!", lockoutOnFailure: true)).IsLockedOut);
            credentials["Password"] = "DifferentPassword456!";
            using var stillLocked = await anonymous.PostAsync("/account/sign-in", new FormUrlEncodedContent(credentials));
            Assert.Equal(HttpStatusCode.TooManyRequests, stillLocked.StatusCode);
            Assert.False((await users.CreateAsync(new AccountUser { Email = "player@example.com" }, "GoodPassword123!")).Succeeded);
        }
        finally { await context.Client.DropDatabaseAsync(databaseName); }
    }
}
