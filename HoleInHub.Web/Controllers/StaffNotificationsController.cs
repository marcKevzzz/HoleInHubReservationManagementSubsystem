using System.Security.Claims;
using HoleInHub.Business.Accounts;
using HoleInHub.Business.Reservations;
using HoleInHub.Web.Accounts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HoleInHubReservationManagementSubsystem.Controllers;

[Authorize(Policy = StaffAuthorization.Workspace), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), Route("staff/notifications")]
public sealed class StaffNotificationsController(NotificationDeliveryService notifications) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(int page, [FromServices] ReservationService reservations, CancellationToken ct)
    {
        var model = await notifications.ListAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, null, page, ct, operational: true, compact: User.IsInRole(StaffRoles.Admin));
        ViewData["NotificationUnread"] = model.Unread;
        ViewData["AttendanceReminders"] = await reservations.AttendanceRemindersAsync(ct);
        ViewData["NotificationBookings"] = await reservations.GetStaffNotificationBookingsAsync(
            model.Items.Select(item => item.ReservationId).OfType<string>().Distinct().ToArray(), ct);
        return View(model);
    }

    [HttpPost("read-visible"), RequestSizeLimit(32768)]
    public async Task<IActionResult> MarkVisibleRead([FromForm] NotificationReadRow[] rows, CancellationToken ct)
    {
        if (!ModelState.IsValid || rows.Length is 0 or > NotificationDeliveryService.PageSize) { return BadRequest(); }
        var unread = await notifications.MarkRowsReadAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, rows, ct, operational: true);
        return Json(new { unread });
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(int page, CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct, operational: true);
        return RedirectToAction(nameof(Index), new { page });
    }

    [HttpPost("read"), RequestSizeLimit(32768)]
    public async Task<IActionResult> MarkRead(NotificationReadRow row, int page, CancellationToken ct)
    {
        if (!ModelState.IsValid) { return BadRequest(); }
        await notifications.MarkRowsReadAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, [row], ct, operational: true);
        return RedirectToAction(nameof(Index), new { page });
    }
}
