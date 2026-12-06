using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HoleInHub.Business;
using HoleInHub.Business.Services;
using HoleInHub.Data.Context;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Web.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

[Trait("Category", "Integration")]
public sealed class OrderingIdentityTests
{
    [Fact]
    public async Task VerifiedCustomerCanConsentAndRedeemExactlyOnce()
    {
        const string callback = "https://ordering.example.test/signin-oidc";
        const string password = "TestingPassword123";
        const string nonce = "ordering-nonce";
        var database = "test_ordering_" + Guid.NewGuid().ToString("N");
        var directory = Directory.CreateTempSubdirectory("hih-ordering-");
        try
        {
            var signing = CreateCertificate(directory.FullName, "signing");
            var encryption = CreateCertificate(directory.FullName, "encryption");
            var settings = new Dictionary<string, string>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                ["MongoDb:DatabaseName"] = database,
                ["MongoDb:ReplicaSetName"] = "rs0",
                ["OrderingIdentity:Enabled"] = "true",
                ["OrderingIdentity:Issuer"] = "https://localhost/",
                ["OrderingIdentity:ClientId"] = "ordering",
                ["OrderingIdentity:RedirectUri"] = callback,
                ["OrderingIdentity:SigningCertificatePath"] = signing.Certificate,
                ["OrderingIdentity:SigningKeyPath"] = signing.Key,
                ["OrderingIdentity:EncryptionCertificatePath"] = encryption.Certificate,
                ["OrderingIdentity:EncryptionKeyPath"] = encryption.Key
            };
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                foreach (var setting in settings)
                {
                    builder.UseSetting(setting.Key, setting.Value);
                }
            });
            using var scope = factory.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
            try
            {
                await new AccountsMigration().UpAsync(context.Database, default);
                await new Migration_033_OrderingCodeRedemptions().UpAsync(context.Database, default);
                var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
                var secret = await access.IssueAsync("Ordering", 30, [IntegrationAccess.AuthenticateOrdering], default);
                var posKey = await access.IssueAsync("POS", 30, [IntegrationAccess.WriteSettlements], default);
                var deletedKey = await access.IssueAsync("Deleted Ordering key", 30, [IntegrationAccess.AuthenticateOrdering], default);
                await access.DeleteAsync(deletedKey[..32], default);
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
                var customer = new AccountUser { Email = "ordering-customer@example.test", EmailConfirmed = true };
                Assert.True((await users.CreateAsync(customer, password)).Succeeded);
                using var browser = factory.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
                var discovery = await browser.GetStringAsync("/.well-known/openid-configuration");
                Assert.Contains("https://localhost/connect/token", discovery);
                var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
                var parameters = new Dictionary<string, string?>
                {
                    ["client_id"] = "ordering",
                    ["redirect_uri"] = callback,
                    ["response_type"] = "code",
                    ["scope"] = "openid",
                    ["state"] = "ordering-state",
                    ["nonce"] = nonce,
                    ["code_challenge_method"] = "S256",
                    ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
                };
                var authorize = QueryHelpers.AddQueryString(OrderingIdentity.AuthorizationPath, parameters);
                using var badCallback = await browser.GetAsync(authorize.Replace("ordering.example.test", "wrong.example.test"));
                Assert.Null(badCallback.Headers.Location);
                using var begin = await browser.GetAsync(authorize);
                var loginUrl = begin.Headers.Location!.OriginalString;
                var login = await browser.GetStringAsync(loginUrl);
                using var signedIn = await browser.PostAsync("/account/sign-in", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = Csrf(login),
                    ["Email"] = customer.Email,
                    ["Password"] = password,
                    ["ReturnUrl"] = QueryHelpers.ParseQuery(new Uri(browser.BaseAddress!, loginUrl).Query)["returnUrl"].ToString()
                }));
                var consent = await browser.GetStringAsync(signedIn.Headers.Location!.OriginalString);
                Assert.Contains("Allow Ordering", consent);
                parameters["__RequestVerificationToken"] = Csrf(consent);
                parameters["decision"] = "deny";
                using var denied = await browser.PostAsync(OrderingIdentity.AuthorizationPath, new FormUrlEncodedContent(parameters));
                Assert.Equal("access_denied", QueryHelpers.ParseQuery(denied.Headers.Location!.Query)["error"].ToString());

                parameters["decision"] = "allow";
                using var allowed = await browser.PostAsync(OrderingIdentity.AuthorizationPath, new FormUrlEncodedContent(parameters));
                Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);
                var response = QueryHelpers.ParseQuery(allowed.Headers.Location!.Query);
                Assert.Equal("ordering-state", response["state"].ToString());
                Assert.False(string.IsNullOrEmpty(response["code"]));
                var tokenRequest = new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["client_id"] = "ordering",
                    ["client_secret"] = secret,
                    ["redirect_uri"] = callback,
                    ["code"] = response["code"].ToString(),
                    ["code_verifier"] = verifier
                };
                foreach (var unauthorizedKey in new[] { posKey, deletedKey })
                {
                    var unauthorized = new Dictionary<string, string>(tokenRequest) { ["client_secret"] = unauthorizedKey };
                    using var deniedToken = await browser.PostAsync(OrderingIdentity.TokenPath, new FormUrlEncodedContent(unauthorized));
                    Assert.Contains("invalid_client", await deniedToken.Content.ReadAsStringAsync());
                }
                var incorrectVerifier = new Dictionary<string, string>(tokenRequest)
                {
                    ["code_verifier"] = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32))
                };
                using var wrong = await browser.PostAsync(OrderingIdentity.TokenPath, new FormUrlEncodedContent(incorrectVerifier));
                Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
                using var token = await browser.PostAsync(OrderingIdentity.TokenPath, new FormUrlEncodedContent(tokenRequest));
                var content = await token.Content.ReadAsStringAsync();
                Assert.True(token.IsSuccessStatusCode, content);
                using var json = JsonDocument.Parse(content);
                using var claims = JsonDocument.Parse(WebEncoders.Base64UrlDecode(json.RootElement.GetProperty("id_token").GetString()!.Split('.')[1]));
                Assert.Equal(BusinessIds.Account(customer.Id), claims.RootElement.GetProperty("sub").GetString());
                Assert.Equal(nonce, claims.RootElement.GetProperty("nonce").GetString());
                Assert.False(claims.RootElement.TryGetProperty("email", out _));
                Assert.False(claims.RootElement.TryGetProperty(OrderingIdentity.AccountClaim, out _));
                using var replay = await browser.PostAsync(OrderingIdentity.TokenPath, new FormUrlEncodedContent(tokenRequest));
                Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
                Assert.Contains("invalid_grant", await replay.Content.ReadAsStringAsync());
            }
            finally { await context.Client.DropDatabaseAsync(database); }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string Csrf(string html) => WebUtility.HtmlDecode(Regex.Match(html,
        "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

    private static (string Certificate, string Key) CreateCertificate(string directory, string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var certificatePath = Path.Combine(directory, name + ".pem");
        var keyPath = Path.Combine(directory, name + ".key");
        File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
        return (certificatePath, keyPath);
    }
}
