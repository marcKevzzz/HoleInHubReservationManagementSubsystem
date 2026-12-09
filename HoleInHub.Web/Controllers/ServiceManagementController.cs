using System.Security.Claims;
using HoleInHub.Business.Accounts;
using HoleInHub.Business.Reservations;
using HoleInHub.Business.Services;
using HoleInHubReservationManagementSubsystem.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace HoleInHubReservationManagementSubsystem.Controllers;

[Authorize(Policy = HoleInHub.Web.Accounts.StaffAuthorization.Workspace, Roles = StaffRoles.VenueManagement)]
[AutoValidateAntiforgeryToken, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("admin/services")]
public sealed class ServiceManagementController(ServiceCatalog catalog, ReservationService reservations) : Controller
{
    private static string PricingField(PricingValidationException error) => error.Field == "BaseRate" ? "RateAmount" : error.Field;

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["BookingTypeNames"] = await catalog.GetTypeNamesAsync(ct);
        return View(await catalog.GetAllAsync(ct));
    }

    [HttpPost("types")]
    public async Task<IActionResult> SaveType(string? currentName, string? name, CancellationToken ct)
    {
        try
        {
            await catalog.SaveTypeAsync(currentName, name, User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", ct);
            TempData["ServiceTypeStatus"] = string.IsNullOrEmpty(currentName) ? "Service type added." : "Service type renamed.";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            TempData["ServiceTypeError"] = error.Message;
            TempData["ServiceTypeAttempt"] = name?.Length <= 80 ? name : null;
            TempData["ServiceTypeCurrent"] = currentName?.Length <= 80 ? currentName : null;
        }
        return RedirectToAction(nameof(Index), new { manageTypes = true });
    }

    [HttpPost("types/remove")]
    public async Task<IActionResult> RemoveType(string? name, CancellationToken ct)
    {
        try
        {
            await catalog.RemoveTypeAsync(name, ct);
            if (Request.Headers.Accept == "application/json") { return Json(new { removed = name }); }
            new ToastNotice("success", "Service type removed", name).Store(TempData);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            if (Request.Headers.Accept == "application/json") { return Conflict(new { error = error.Message }); }
            new ToastNotice("error", "Service type could not be removed", error.Message).Store(TempData);
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("coach-rollout")]
    public async Task<IActionResult> CoachRollout(CancellationToken ct) => View(await reservations.GetCoachRolloutAsync(ct));

    [HttpGet("new")]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        await LoadBookingTypesAsync(ct);
        return View("Edit", new ServiceEditorForm
        {
            Availability = ServiceAvailabilityRules.Defaults("Regular").Select(ServiceAvailabilityRow.From).ToList()
        }.LoadPricing(PricingRules.Default("Regular")));
    }
    [HttpGet("{id}/edit")]
    public async Task<IActionResult> Edit(string id, CancellationToken ct, bool activate = false)
    {
        await LoadBookingTypesAsync(ct);
        if (await catalog.GetAsync(id, ct) is not { } item) { return NotFound(); }
        var form = ServiceEditorForm.From(item);
        ViewData["MediaNames"] = await catalog.MediaNamesAsync(form.Images, ct);
        if (activate && HoleInHub.Data.Services.SeasonalRental.IsPackage(id))
        {
            form.Active = true;
            ViewData["ConfigureRentalDates"] = true;
        }
        return View(form);
    }
    private async Task LoadBookingTypesAsync(CancellationToken ct)
    {
        ViewData["Coaches"] = await reservations.CoachesAsync(ct);
        ViewData["Bays"] = await reservations.GetResourceDirectoryAsync(ct);
        ViewData["BookingTypeNames"] = await catalog.GetTypeNamesAsync(ct);
    }

    [HttpPost("reorder")]
    public async Task<IActionResult> Reorder(string positions, CancellationToken ct)
    {
        try
        {
            var rows = System.Text.Json.JsonSerializer.Deserialize<ServicePosition[]>(positions ?? "[]", new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            await catalog.ReorderAsync(rows, User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", ct);
            return Json(new { rows = await catalog.GetAllAsync(ct) });
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return Conflict(new { error = "Could not save the order. Reload services and try again." });
        }
    }
    [HttpPost("save"), RequestSizeLimit(25165824), RequestFormLimits(MultipartBodyLengthLimit = 25165824)]
    public async Task<IActionResult> Save(ServiceEditorForm form, CancellationToken ct, bool scheduleLessons = false)
    {
        if (ModelState.IsValid)
        {
            try
            {
                var uploads = await EditorImageUploads.ReadAsync(form.Uploads, ct);
                var fileNames = EditorImageUploads.FileNames(form.Uploads);
                if (scheduleLessons)
                {
                    if (form.BookingService != "KpgaGroup" || !HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<ReservationPolicy>>().Value.SharedClassesEnabled)
                    { throw new ArgumentException("Select a Korean lesson program with shared enrollment enabled."); }
                    form.Active = true;
                }
                form.JuniorOnly = !form.Create && (await catalog.GetAsync(form.Id, ct))?.JuniorOnly == true;
                await catalog.SaveAsync(form.Command(), uploads, User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", ct, fileNames);
                new ToastNotice("success", form.Create ? "Service added" : "Service updated",
                    form.Active ? "Published on the customer services page." : "Saved as inactive.").Store(TempData);
                var destination = scheduleLessons ? Url.Action("Packages", "GroupClasses", new { offering = form.Id }) : Url.Action(nameof(Index));
                if (Request.Headers.Accept == "application/json") { return Json(new { redirect = destination }); }
                return LocalRedirect(destination!);
            }
            catch (ServiceImpactException error)
            {
                if (Request.Headers.Accept == "application/json")
                { return Conflict(new { error = error.Message, acknowledgement = error.Acknowledgement }); }
                form.ImpactAcknowledgement = error.Acknowledgement;
                ModelState.AddModelError("", error.Message);
            }
            catch (PricingValidationException error)
            {
                ModelState.AddModelError(PricingField(error), error.Message);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                if (Request.Headers.Accept == "application/json")
                {
                    return UnprocessableEntity(new { error = error.Message });
                }

                ModelState.AddModelError("", error.Message);
            }
        }
        if (Request.Headers.Accept == "application/json")
        {
            return UnprocessableEntity(new { error = "Check the highlighted fields and try again.", fields = ModelState.Where(pair => pair.Value?.Errors.Count > 0).ToDictionary(pair => pair.Key, pair => pair.Value!.Errors[0].ErrorMessage) });
        }

        await LoadBookingTypesAsync(ct);
        ViewData["MediaNames"] = await catalog.MediaNamesAsync(form.Images, ct);
        return View("Edit", form);
    }
    [HttpPost("{id}/state")]
    public async Task<IActionResult> State(string id, long revision, string commandId, string operation, CancellationToken ct, DateOnly? seasonStart = null, DateOnly? seasonEnd = null)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        try
        {
            await catalog.SetStateAsync(id, revision, commandId, operation, User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", ct, seasonStart, seasonEnd);
            new ToastNotice("success", operation switch { "activate" => "Service activated", "delete" => "Service deleted", _ => "Service deactivated" }).Store(TempData);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            if (Request.Headers.Accept == "application/json")
            {
                return Conflict(new { error = error.Message });
            }

            new ToastNotice("error", "Service not changed", error.Message).Store(TempData);
        }
        if (Request.Headers.Accept == "application/json")
        {
            return Json(new { redirect = Url.Action(nameof(Index)) });
        }

        return RedirectToAction(nameof(Index));
    }
}

[AllowAnonymous]
public sealed class ServiceMediaController(ServiceCatalog catalog) : Controller
{
    [HttpGet("/media/services/{id}")]
    public async Task<IActionResult> Image(string id, CancellationToken ct)
    {
        var video = id.EndsWith(".mp4", StringComparison.Ordinal);
        var image = await catalog.ImageAsync(video ? id[..^4] : id, ct);
        if (image is null || video != (image.ContentType == "video/mp4"))
        {
            return NotFound();
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.CacheControl = "public,max-age=31536000,immutable";
        return File(image.Content, image.ContentType, enableRangeProcessing: video);
    }
}
