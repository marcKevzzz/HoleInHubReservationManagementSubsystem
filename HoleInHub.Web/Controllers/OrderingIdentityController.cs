using System.Security.Claims;
using HoleInHub.Business;
using HoleInHub.Business.Accounts;
using HoleInHub.Web.Accounts;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace HoleInHub.Web.Controllers;

[AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OrderingIdentityController(UserManager<AccountUser> users, SignInManager<AccountUser> signIn,
    TimeProvider clock) : Controller
{
    private const string Scheme = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;

    [HttpGet(OrderingIdentity.AuthorizationPath)]
    public Task<IActionResult> RequestConsent() => AuthorizeOrderingAsync(null);

    [HttpPost(OrderingIdentity.AuthorizationPath), ValidateAntiForgeryToken]
    public Task<IActionResult> SubmitConsent(string? decision) => AuthorizeOrderingAsync(decision);

    private async Task<IActionResult> AuthorizeOrderingAsync(string? decision)
    {
        var request = HttpContext.GetOpenIddictServerRequest();
        if (request is null) { return NotFound(); }
        if (request.Prompt == PromptValues.None) { return ProtocolError(Errors.InteractionRequired); }
        if (request.Prompt is not (null or "" or PromptValues.Consent)) { return ProtocolError(Errors.InvalidRequest); }

        var parameters = new Dictionary<string, string?>
        {
            [Parameters.ClientId] = request.ClientId,
            [Parameters.RedirectUri] = request.RedirectUri,
            [Parameters.ResponseType] = request.ResponseType,
            [Parameters.ResponseMode] = request.ResponseMode,
            [Parameters.Scope] = request.Scope,
            [Parameters.State] = request.State,
            [Parameters.Nonce] = request.Nonce,
            [Parameters.CodeChallenge] = request.CodeChallenge,
            [Parameters.CodeChallengeMethod] = request.CodeChallengeMethod,
            [Parameters.Prompt] = request.Prompt
        };
        var continuation = Request.PathBase + OrderingIdentity.AuthorizationPath + QueryString.Create(parameters);
        if (continuation.Length > 2048) { return ProtocolError(Errors.InvalidRequest); }
        if (decision == "deny") { return ProtocolError(Errors.AccessDenied); }

        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie.Principal is null)
        {
            var workspace = await HttpContext.AuthenticateAsync(StaffPinAccess.Scheme);
            if (workspace.Succeeded) { return ProtocolError(Errors.AccessDenied); }
            return RedirectToAction(nameof(AccountController.SignIn), "Account", new { returnUrl = continuation });
        }
        var user = await signIn.ValidateSecurityStampAsync(cookie.Principal);
        if (!IsCustomer(user)) { return ProtocolError(Errors.AccessDenied); }
        if (!user!.EmailConfirmed)
        {
            return RedirectToAction(nameof(AccountController.VerifyEmail), "Account", new { returnUrl = continuation });
        }
        if (decision != "allow") { return View("~/Views/Account/OrderingConsent.cshtml", parameters); }

        var identity = new ClaimsIdentity(Scheme);
        identity.SetClaim(Claims.Subject, BusinessIds.Account(user.Id));
        // The encrypted authorization code carries these values for redemption only.
        identity.SetClaim(OrderingIdentity.AccountClaim, user.Id);
        identity.SetClaim(OrderingIdentity.StampClaim, user.SecurityStamp);
        identity.SetClaim(OrderingIdentity.RedemptionClaim, Guid.NewGuid().ToString("N"));
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(Scopes.OpenId);
        return SignIn(principal, Scheme);
    }

    [HttpPost(OrderingIdentity.TokenPath)]
    public async Task<IActionResult> Exchange([FromServices] OrderingSignIn ordering, CancellationToken ct)
    {
        if (HttpContext.GetOpenIddictServerRequest() is null) { return NotFound(); }
        var result = await HttpContext.AuthenticateAsync(Scheme);
        if (result.Principal is not { } principal
            || principal.GetClaim(OrderingIdentity.AccountClaim) is not { } accountId
            || principal.GetClaim(OrderingIdentity.RedemptionClaim) is not { } redemptionId
            || principal.GetExpirationDate() is not { } expires)
        {
            return ProtocolError(Errors.InvalidGrant);
        }

        var user = await users.FindByIdAsync(accountId);
        if (!IsCustomer(user) || !user!.EmailConfirmed || user.SecurityStamp != principal.GetClaim(OrderingIdentity.StampClaim)
            || !await ordering.RedeemAsync(redemptionId, expires.UtcDateTime.AddHours(1), ct))
        {
            return ProtocolError(Errors.InvalidGrant);
        }
        return SignIn(principal, Scheme);
    }

    private bool IsCustomer(AccountUser? user) => user is not null && user.Roles.Contains("Customer")
        && !user.Roles.Any(StaffRoles.Workspace.Contains)
        && (user.LockoutEnd is null || user.LockoutEnd <= clock.GetUtcNow());

    private ForbidResult ProtocolError(string error) => Forbid(new AuthenticationProperties(new Dictionary<string, string?>
    {
        [OpenIddictServerAspNetCoreConstants.Properties.Error] = error
    }), Scheme);
}
