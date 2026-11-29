using System.Diagnostics;
using HoleInHub.Business.Services;
using HoleInHubReservationManagementSubsystem.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace HoleInHubReservationManagementSubsystem.Controllers;

public class HomeController(IServiceCatalog catalog, HoleInHub.Business.Settings.OperationalSettings? settings = null) : Controller
{
    public IActionResult Index()
    {
        return View();
    }

    public IActionResult About() => View();
    [HttpGet("/venue/social/{network}")]
    public async Task<IActionResult> Social(string network, CancellationToken ct)
    {
        var venue = settings is null ? new HoleInHub.Business.Settings.SettingsEdit() : await settings.GetAsync(ct);
        return network switch
        {
            "facebook" => Redirect(venue.FacebookUrl),
            "instagram" => Redirect(venue.InstagramUrl),
            "tiktok" => Redirect(venue.TikTokUrl),
            "grab" => Redirect(venue.GrabUrl),
            _ => NotFound()
        };
    }
    public IActionResult Gallery() => View();
    public async Task<IActionResult> Contacts(CancellationToken ct)
    {
        try { return View(settings is null ? null : await settings.GetAsync(ct)); }
        catch (Exception error) when (ServiceAvailability.Translate(error) is not null) { return View(); }
    }
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Services(CancellationToken ct)
    {
        try { return View(await catalog.GetActiveAsync(ct)); }
        catch (Exception error) when (ServiceAvailability.Translate(error) is not null)
        {
            ViewData["CatalogUnavailable"] = true;
            return View(Array.Empty<ServiceCatalogItem>());
        }
    }

    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> ServiceCatalog(CancellationToken ct)
    {
        try { return PartialView("_ServiceCatalog", await catalog.GetActiveAsync(ct)); }
        catch (Exception error) when (ServiceAvailability.Translate(error) is not null)
        { return StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }

    public IActionResult Privacy() => Redirect("/policies#privacy");

    [HttpGet, ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> ChatPopular([FromServices] HoleInHub.Business.Reservations.ReservationService reservations, CancellationToken ct)
    {
        try
        {
            var (services, bays) = await reservations.PopularChoicesAsync(catalog, ct);
            return Json(new { services, bays });
        }
        catch (Exception error) when (ServiceAvailability.Translate(error) is not null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ChatServices(CancellationToken ct)
    {
        try
        {
            var items = await catalog.GetActiveAsync(ct);
            return Json(items.Select(item => new { item.Title, item.Summary, item.RateText, item.Details, item.ActionUrl }));
        }
        catch (Exception error) when (ServiceAvailability.Translate(error) is not null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}

