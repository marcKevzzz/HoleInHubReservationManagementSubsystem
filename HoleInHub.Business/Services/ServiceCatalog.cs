using HoleInHub.Data.Services;

namespace HoleInHub.Business.Services;

public sealed record ServiceCatalogItem(string Id, string Title, string ImagePath, string Summary,
    string RateText, string Details, string ActionLabel, string ActionUrl)
{
    public bool JuniorOnly { get; init; }
    public int? MaxPax { get; init; }
    public bool CombinedBayPricing { get; init; }
    public string[] Images { get; init; } = [];
    public string[] BookingClips { get; init; } = [];
    public string? BookingCoverClip { get; init; }
    public string DepositText { get; init; } = "";
    public string BookingService { get; init; } = "";
    public bool? CustomerSelectsBays { get; init; }
    public string[]? AllowedBayIds { get; init; }
    public ServiceAvailabilityRule[]? AvailabilityRules { get; init; }
}

public interface IServiceCatalog
{
    Task<IReadOnlyList<ServiceCatalogItem>> GetActiveAsync(CancellationToken ct);
}

public sealed partial class ServiceCatalog(ServiceCatalogPersistence persistence) : IServiceCatalog
{
    public async Task<IReadOnlyList<ServiceCatalogItem>> GetActiveAsync(CancellationToken ct)
    {
        var records = await persistence.GetActiveAsync(ct);
        return records.Select(x => new ServiceCatalogItem(x.Id, x.Title,
            x.ImagePath.StartsWith("/media/", StringComparison.Ordinal) && !x.ImagePath.Contains("..") && !x.ImagePath.Contains('\\')
                ? x.ImagePath : "/media/facebook/venue-overview.webp",
            x.Summary, !SeasonalRental.IsPackage(x.Id) && x.Pricing is { } pricing ? Reservations.PricingRules.Summary(x.BookingService, pricing) : x.RateText, x.Details,
            "Request a booking", "/Reservations/Create?service=" + Uri.EscapeDataString(x.Id == x.BookingService ? x.BookingService : $"{x.BookingService}:{x.Id}"))
        {
            JuniorOnly = x.JuniorOnly,
            MaxPax = x.MaxPax,
            CombinedBayPricing = x.Pricing?.VipBayRate is not null,
            Images = ImagePaths(x),
            BookingClips = x.BookingClips ?? [],
            BookingCoverClip = x.BookingCoverClip,
            DepositText = FormatDeposit(x.DepositType, x.DepositValue),
            BookingService = x.BookingService,
            CustomerSelectsBays = x.CustomerSelectsBays,
            AllowedBayIds = x.AllowedBayIds,
            AvailabilityRules = x.AvailabilityRules
        }).ToArray();
    }
}
