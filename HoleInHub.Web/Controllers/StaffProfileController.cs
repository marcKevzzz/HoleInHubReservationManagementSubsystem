using System.Security.Claims;
using HoleInHub.Business.Accounts;
using HoleInHub.Web.Accounts;
using HoleInHub.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace HoleInHubReservationManagementSubsystem.Controllers;

[Authorize(Policy = StaffAuthorization.Workspace), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class StaffProfileController(UserManager<AccountUser> users, StaffPinAccess access, AccountService accounts) : Controller
{
    [HttpGet("/staff/profile")]
    public async Task<IActionResult> Index(CancellationToken ct, bool edit = false)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) { return Challenge(StaffPinAccess.Scheme); }
        ViewData["ProfileEditing"] = edit;
        return await RenderAsync(user, new AccountProfileModel
        {
            FirstName = user.FirstName,
            LastName = user.LastName,
            Phone = ContactRules.PhoneDigits(user.Phone),
            Address = user.Address,
            Birthdate = user.Birthdate
        }, ct);
    }

    [HttpPost("/staff/profile")]
    public async Task<IActionResult> Save(AccountProfileModel model, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) { return Challenge(StaffPinAccess.Scheme); }
        if (!string.IsNullOrEmpty(model.PhoneCountry) && !ContactRules.IsCountryPhone(model.PhoneCountry, model.Phone))
        {
            ModelState.AddModelError(nameof(model.Phone), "Check the contact number's length and selected country code.");
        }
        if (!ModelState.IsValid) { return await RenderAsync(user, model, ct); }
        user.FirstName = model.FirstName.Trim();
        user.LastName = model.LastName.Trim();
        user.Phone = ContactRules.PhoneDigits(model.Phone);
        user.Birthdate = model.Birthdate;
        user.Address = string.IsNullOrWhiteSpace(model.Address) ? null : model.Address.Trim();
        if (!(await users.UpdateAsync(user)).Succeeded)
        {
            ModelState.AddModelError("", "Your profile could not be saved. Reload the page and try again.");
            return await RenderAsync(user, model, ct);
        }
        TempData["ProfileSaved"] = "Your profile has been updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("/staff/profile/photo")]
    [HttpGet("/staff/profile/photos/{accountId}", Name = "staff-account-avatar")]
    public async Task<IActionResult> Photo([FromRoute] string? accountId, CancellationToken ct)
    {
        accountId ??= User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(accountId) || accountId.Length > 100) { return NotFound(); }
        var image = await accounts.ReadProfilePhotoAsync(accountId, ct);
        if (image is not { } photo) { return NotFound(); }
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(photo.Bytes, photo.ContentType);
    }

    [HttpPost("/staff/profile/photo")]
    [RequestSizeLimit(ProfilePhotoUpload.RequestBytes), RequestFormLimits(MultipartBodyLengthLimit = ProfilePhotoUpload.RequestBytes)]
    public async Task<IActionResult> SavePhoto([FromForm] IFormFile? photo, CancellationToken ct)
    {
        var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (accountId is null) { return Challenge(StaffPinAccess.Scheme); }
        try
        {
            await ProfilePhotoUpload.SaveAsync(accounts, accountId, ModelState.IsValid ? photo : null, ct);
            TempData["ProfileSaved"] = "Your profile photo has been updated.";
        }
        catch (ArgumentException error) { TempData["ProfilePhotoError"] = error.Message; }
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> RenderAsync(AccountUser user, AccountProfileModel model, CancellationToken ct)
    {
        ViewData["Email"] = user.Email;
        ViewData["ProfileRole"] = StaffRoles.Workspace.FirstOrDefault(role => user.Roles.Contains(role));
        ViewData["HasProfilePhoto"] = await accounts.HasProfilePhotoAsync(user.Id, ct);
        ViewData["CanSetPin"] = access.Enabled && !access.IsPresentation && StaffPinAccess.GetPinRoles(user).Any();
        return View("Index", model);
    }
}
