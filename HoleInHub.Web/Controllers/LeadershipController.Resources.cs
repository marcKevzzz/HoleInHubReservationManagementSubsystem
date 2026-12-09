using HoleInHub.Business.Accounts;
using HoleInHub.Business.Reservations;
using HoleInHub.Business.Services;
using HoleInHubReservationManagementSubsystem.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HoleInHubReservationManagementSubsystem.Controllers;

public sealed partial class LeadershipController
{
    [Authorize(Roles = StaffRoles.VenueManagement), HttpGet("/admin/resources")]
    public async Task<IActionResult> Resources(CancellationToken ct) => View((await reservations.GetResourceDirectoryAsync(ct))
        .Select(WithDefaultMedia).ToArray());

    [Authorize(Roles = StaffRoles.VenueManagement), HttpGet("/admin/resources/new")]
    public IActionResult NewBay() => BayEditor(new(), true);

    [Authorize(Roles = StaffRoles.VenueManagement), HttpGet("/admin/resources/bay/{id}")]
    public async Task<IActionResult> BayDetails(string id, [FromServices] ServiceCatalog catalog, CancellationToken ct)
    {
        var bay = (await reservations.GetResourceDirectoryAsync(ct)).FirstOrDefault(entry => entry.Id == id);
        if (bay is null) { return NotFound(); }
        bay = WithDefaultMedia(bay);
        ViewData["MediaNames"] = await catalog.MediaNamesAsync(bay.Images, ct);
        return BayEditor(new()
        {
            Id = bay.Id,
            Name = bay.Name,
            Service = bay.Service,
            Active = bay.Active,
            ExpectedRevision = bay.Revision,
            MaxPlayers = bay.MaxPlayers,
            MaxTotalGuests = bay.MaxTotalGuests,
            MaxNonPlayers = bay.MaxNonPlayers,
            Location = bay.Location,
            Description = bay.Description,
            Images = bay.Images,
            BookingClips = bay.BookingClips,
            BookingCoverClip = bay.BookingCoverClip
        }, false);
    }

    [Authorize(Roles = StaffRoles.VenueManagement), HttpPost("/admin/resources"), RequestSizeLimit(25165824), RequestFormLimits(MultipartBodyLengthLimit = 25165824)]
    public Task<IActionResult> AddBay(BayEditorForm form, CancellationToken ct) => SaveBayAsync(form, true, ct);

    [Authorize(Roles = StaffRoles.VenueManagement), HttpPost("/admin/resources/edit"), RequestSizeLimit(25165824), RequestFormLimits(MultipartBodyLengthLimit = 25165824)]
    public Task<IActionResult> EditBay(BayEditorForm form, CancellationToken ct) => SaveBayAsync(form, false, ct);

    private async Task<IActionResult> SaveBayAsync(BayEditorForm form, bool create, CancellationToken ct)
    {
        try
        {
            if (!ModelState.IsValid) { throw new ReservationValidationException("Enter a bay name, a valid ID, and whole numbers for capacity."); }
            var bay = create ? null : (await reservations.GetResourceDirectoryAsync(ct)).FirstOrDefault(entry => entry.Id == form.Id);
            var presentation = await form.PresentationAsync(bay is null ? [] : WithDefaultMedia(bay).Images, ct);
            if (create)
            {
                await reservations.AddBayAsync(form.Id, form.Name, form.Service, form.MaxPlayers, form.MaxTotalGuests, form.MaxNonPlayers, ct, presentation, form.Active ?? true);
            }
            else if (!await reservations.EditBayAsync(form.Id, form.Name, form.Service, form.MaxPlayers, form.MaxTotalGuests,
                form.MaxNonPlayers, form.ExpectedRevision, form.CapacityAcknowledgement, ct, presentation, form.Active))
            { return NotFound(new { error = "This bay no longer exists. Reload the inventory." }); }
            new ToastNotice("success", create ? "Bay added" : "Bay updated", $"{form.Name.Trim()} has been saved.").Store(TempData);
            return ResourceSaved();
        }
        catch (ResourceCapacityWarningException ex)
        {
            if (WantsResourceJson) { return Conflict(new { error = ex.Message, acknowledgement = ex.Acknowledgement }); }
            ModelState.Remove(nameof(form.CapacityAcknowledgement));
            form.CapacityAcknowledgement = ex.Acknowledgement;
            ModelState.AddModelError("", ex.Message + " Select Save bay again to apply these limits.");
        }
        catch (Exception ex) when (ex is ReservationValidationException or ArgumentException)
        {
            if (WantsResourceJson) { return Conflict(new { error = ex.Message }); }
            ModelState.AddModelError("", ex.Message);
        }
        if (form.Uploads.Count != 0) { ModelState.AddModelError("", "Choose the new media again before saving."); }
        form.Images = form.Images.Where(path => BayBookingMedia.SafePath(path)).ToArray();
        return BayEditor(form, create);
    }

    private ViewResult BayEditor(BayEditorForm form, bool create)
    {
        ViewData["CreateBay"] = create;
        ViewData["LeadershipPage"] = nameof(Resources);
        return View("BayEditor", form);
    }

    private ResourceDirectoryEntry WithDefaultMedia(ResourceDirectoryEntry bay)
    {
        var configuration = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var (clips, cover) = bay.HasSavedBookingMedia ? (bay.BookingClips, bay.BookingCoverClip)
            : BayBookingMedia.DefaultVideos(configuration, bay.Id, bay.Images.Length > 0);
        return bay with
        {
            Images = bay.HasSavedPresentation ? bay.Images : BayBookingMedia.DefaultPhotos(configuration, bay.Id, cover),
            BookingClips = clips,
            BookingCoverClip = cover
        };
    }
}
