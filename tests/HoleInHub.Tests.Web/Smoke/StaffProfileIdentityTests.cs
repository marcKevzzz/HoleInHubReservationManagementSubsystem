using System.Net;
using System.Text.RegularExpressions;
using HoleInHub.Data.Context;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Web.Accounts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

[Trait("Category", "Integration")]
public sealed class StaffProfileIdentityTests
{
    [Fact]
    public async Task OwnProfileSavesContactAndPhotoWithoutChangingCredentialsOrRole()
    {
        var database = "test_staff_profile_" + Guid.NewGuid().ToString("N");
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseEnvironment("Testing").ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                ["MongoDb:DatabaseName"] = database,
                ["MongoDb:ReplicaSetName"] = "rs0",
                ["Smtp:Host"] = ""
            })).ConfigureTestServices(services => services.AddDataProtection().UseEphemeralDataProtectionProvider()));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            await new AccountsMigration().UpAsync(context.Database, default);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var user = new AccountUser { Email = "profile-admin@example.test", FirstName = "Original", LastName = "Admin", Phone = "09123456789", EmailConfirmed = true, Roles = ["Admin"] };
            Assert.True((await users.CreateAsync(user, "OriginalPassword123")).Succeeded);
            user.Roles = ["Admin"];
            Assert.True((await users.UpdateAsync(user)).Succeeded);
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            var login = await client.GetStringAsync("/account/sign-in");
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/account/sign-in", Form(login, new() { ["Email"] = user.Email, ["Password"] = "OriginalPassword123" }))).StatusCode);
            var profile = await client.GetStringAsync("/staff/profile");
            Assert.Contains("Original Admin", profile);
            Assert.Contains("staff-user-menu", profile);
            Assert.Contains("data-nav-layout=\"profile\"", profile);
            Assert.DoesNotContain("Change PIN", profile);
            Assert.DoesNotContain("CurrentPassword", profile);
            Assert.Matches("class=\"person-avatar\"[^>]*>\\s*OA\\s*</span>", profile);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/staff/profile", new FormUrlEncodedContent([]))).StatusCode);
            var saved = await client.PostAsync("/staff/profile", Form(profile, new()
            {
                ["FirstName"] = "Updated",
                ["LastName"] = "Admin",
                ["Phone"] = "+821012345678",
                ["Birthdate"] = "1990-01-01",
                ["Address"] = "50 Holy Spirit Drive",
                ["Id"] = "someone-else",
                ["Email"] = "different@example.test",
                ["Roles"] = "Customer"
            }));
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            var current = (await users.FindByIdAsync(user.Id))!;
            Assert.Equal("Updated", current.FirstName);
            Assert.Equal(user.Email, current.Email);
            Assert.Equal(new[] { "Admin" }, current.Roles);
            Assert.Equal(user.SecurityStamp, (await users.FindByIdAsync(user.Id))!.SecurityStamp);
            Assert.Equal(new DateOnly(1990, 1, 1), current.Birthdate);
            Assert.Equal("50 Holy Spirit Drive", current.Address);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/staff/profile/password", Form(profile, []))).StatusCode);
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a93sAAAAASUVORK5CYII=");
            using var upload = new MultipartFormDataContent();
            upload.Add(new StringContent(Token(profile)), "__RequestVerificationToken");
            upload.Add(new ByteArrayContent(png), "photo", "photo.png");
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/staff/profile/photo", upload)).StatusCode);
            Assert.Equal(png, await client.GetByteArrayAsync("/staff/profile/photo"));
            var updatedProfile = await client.GetStringAsync("/staff/profile");
            Assert.Equal(2, Regex.Matches(updatedProfile, "src=\"/staff/profile/photo\"").Count);
            var directory = await client.GetStringAsync("/staff/people");
            Assert.Contains($"/staff/profile/photos/{user.Id}", directory);
            var details = await client.GetStringAsync($"/staff/people/{user.Id}");
            Assert.Contains($"/staff/profile/photos/{user.Id}", details);
            Assert.Contains("1 Jan 1990", details);
            Assert.Contains("50 Holy Spirit Drive", details);
            Assert.Equal(png, await client.GetByteArrayAsync($"/staff/profile/photos/{user.Id}"));
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }

    private static FormUrlEncodedContent Form(string html, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = Token(html);
        return new(fields);
    }

    private static string Token(string html) =>
        WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
}
