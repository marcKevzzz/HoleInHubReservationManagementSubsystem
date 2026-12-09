using System.Security.Cryptography.X509Certificates;
using HoleInHub.Business.Accounts;
using HoleInHub.Business.Services;
using Microsoft.AspNetCore;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace HoleInHub.Web.Accounts;

public static class OrderingIdentity
{
    public const string AuthorizationPath = "/connect/authorize";
    public const string TokenPath = "/connect/token";
    public const string AccountClaim = "ordering_account";
    public const string StampClaim = "ordering_stamp";
    public const string RedemptionClaim = "ordering_redemption";

    public static void AddOrderingSignIn(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<OrderingSignIn>();
        var settings = configuration.GetSection("OrderingIdentity");
        if (!settings.GetValue<bool>("Enabled")) { return; }

        var issuer = HttpsUri(settings["Issuer"]);
        var callback = HttpsUri(settings["RedirectUri"]);
        var clientId = settings["ClientId"];
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new InvalidOperationException("OrderingIdentity requires a client ID.");
        }
        var signing = LoadCertificate(settings, "Signing");
        var encryption = LoadCertificate(settings, "Encryption");

        services.AddOpenIddict().AddServer(options =>
        {
            options.SetIssuer(issuer)
                .SetConfigurationEndpointUris("/.well-known/openid-configuration")
                .SetJsonWebKeySetEndpointUris("/.well-known/jwks")
                .SetAuthorizationEndpointUris(AuthorizationPath)
                .SetTokenEndpointUris(TokenPath)
                .AllowAuthorizationCodeFlow()
                .RequireProofKeyForCodeExchange()
                .SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(2))
                .SetIdentityTokenLifetime(TimeSpan.FromMinutes(5))
                .AddSigningCertificate(signing)
                .AddEncryptionCertificate(encryption)
                .EnableDegradedMode();

            options.UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough();

            options.AddEventHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(builder =>
                builder.UseInlineHandler(context =>
                {
                    var request = context.Request;
                    if (request.ClientId != clientId || request.RedirectUri != callback.OriginalString)
                    {
                        context.Reject(Errors.InvalidRequest, "Invalid Ordering client or callback.");
                    }
                    else if (request.ResponseType != ResponseTypes.Code || request.Scope != Scopes.OpenId || request.ResponseMode is not (null or "" or ResponseModes.Query)
                        || request.CodeChallengeMethod != CodeChallengeMethods.Sha256
                        || request.CodeChallenge is not { Length: 43 } || string.IsNullOrEmpty(request.State)
                        || string.IsNullOrEmpty(request.Nonce) || request.State.Length > 512 || request.Nonce.Length > 256)
                    {
                        context.Reject(Errors.InvalidRequest, "Use openid, PKCE S256, state and nonce.");
                    }
                    return default;
                }));

            options.AddEventHandler<OpenIddictServerEvents.ValidateTokenRequestContext>(builder =>
                builder.UseInlineHandler(async context =>
                {
                    var http = context.Transaction.GetHttpRequest()?.HttpContext;
                    if (context.Request.ClientId != clientId || http is null
                        || context.Request.ClientSecret is not { Length: 97 } key)
                    {
                        context.Reject(Errors.InvalidClient, "Invalid Ordering credentials.");
                        return;
                    }

                    var access = http.RequestServices.GetRequiredService<IntegrationAccess>();
                    var check = await access.CheckAsync(key, IntegrationAccess.AuthenticateOrdering, http.RequestAborted);
                    if (check.RetryAfterSeconds is { } seconds)
                    {
                        http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        context.Reject(Errors.TemporarilyUnavailable, "This integration is temporarily paused.");
                    }
                    else if (check.Status != 200)
                    {
                        context.Reject(Errors.InvalidClient, "Invalid Ordering credentials.");
                    }
                }));
        });
    }

    private static Uri HttpsUri(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0)
        {
            throw new InvalidOperationException("OrderingIdentity requires an absolute HTTPS issuer and callback.");
        }
        return uri;
    }

    private static X509Certificate2 LoadCertificate(IConfiguration settings, string usage) =>
        X509Certificate2.CreateFromPemFile(
            settings[usage + "CertificatePath"] ?? throw new InvalidOperationException($"Missing {usage} certificate path."),
            settings[usage + "KeyPath"] ?? throw new InvalidOperationException($"Missing {usage} key path."));
}
