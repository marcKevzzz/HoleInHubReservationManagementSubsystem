using System.Security.Cryptography;
using System.Text.Json;
using HoleInHub.Data.Reservations;
using HoleInHub.Data.Services;

namespace HoleInHub.Business.Reservations;

public sealed partial class ReservationService
{
    public async Task<BookingPriceQuote> GetPackageDepositQuoteAsync(string serviceId, string packageId, int learners, CancellationToken ct)
    {
        if (!SharedClassesEnabled || learners is < 1 or > 8)
        { throw new ReservationValidationException("Choose an available lesson package."); }
        var entry = await ResolveBookingServiceAsync("KpgaGroup", serviceId, ct);
        var package = (await persistence.PackagesAsync(serviceId, ct)).SingleOrDefault(x => x.PackageId == packageId)
            ?? throw new ReservationValidationException("This package has closed. Choose another schedule.");
        var total = package.PricePerLearner * learners;
        var sessions = await Task.WhenAll(package.ClassSessionIds.Select(id => persistence.ClassAsync(id, ct)));
        if (sessions.Length == 0 || sessions.Any(lesson => lesson is null))
        { throw new ReservationValidationException("Choose an available package."); }
        var deposit = policy.Value.ReservationDepositsEnabled ? PackageDeposit(entry, total, sessions) : 0;
        if (deposit > 0)
        { DepositDeadline("KpgaGroup", sessions[0]!.StartUtc, (clock ?? TimeProvider.System).GetUtcNow(), true); }
        return new(total, deposit, entry?.Revision ?? 0, []);
    }

    private static decimal PackageDeposit(ServiceCatalogRecord? entry, decimal total, ClassSessionRecord?[] sessions) =>
        DepositForTotal(entry, total, sessions.Max(lesson => (int)(lesson!.EndUtc - lesson.StartUtc).TotalMinutes),
            sessions.Max(lesson => lesson!.ResourceIds.Length));
    public async Task<BookingPriceQuote> GetQuoteAsync(DateOnly date, TimeOnly startTime, int durationMinutes,
        string service, string? serviceEntryId, int bayCount, bool demoAllowed, CancellationToken ct, string[]? resourceIds = null)
    {
        if (service == "WholeShop" && !policy.Value.ReservationDepositsEnabled && (!demoAllowed || !effectivePolicy.DemoPaymentsEnabled))
        {
            throw new ReservationValidationException("Whole-shop demo bookings are unavailable.");
        }
        var record = await ResolveBookingServiceAsync(service, serviceEntryId, ct);
        PreviewServiceInterval(record, date, startTime, durationMinutes, service);
        if (service == "WholeShop")
        {
            var bays = await GetAvailabilityAsync(date, startTime, durationMinutes, service, ct, serviceEntryId);
            if (bays.Count == 0 || bays.Any(bay => !bay.Available))
            { throw new ReservationValidationException(BookingRules.WholeShopUnavailable, nameof(SubmitReservationRequest.StartTime)); }
        }
        if (RequiresCoach(service) && !(await GetAvailabilityAsync(date, startTime, durationMinutes, service, ct, serviceEntryId)).Any(bay => bay.Available))
        { throw new ReservationValidationException(CoachUnavailable, nameof(SubmitReservationRequest.StartTime)); }
        var vipBays = await CountPricedVipBaysAsync(record, resourceIds, bayCount, ct);
        var reviewService = vipBays > 0 ? "VIP" : service;
        if (vipBays > 0)
        {
            await LoadOperationalPolicyAsync(ct);
            GetReviewDeadline(reviewService, ReservationRules.Interval(date, startTime, durationMinutes).Start, (clock ?? TimeProvider.System).GetUtcNow());
        }
        var quote = PriceBooking(record, service, date, startTime, durationMinutes, bayCount, vipBays);
        if (service != "WholeShop" && !policy.Value.ReservationDepositsEnabled)
        { return quote with { DepositAmount = 0 }; }
        if (service != "WholeShop" && quote.DepositAmount > 0)
        {
            await LoadOperationalPolicyAsync(ct);
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            DepositDeadline(reviewService, ReservationRules.Interval(date, startTime, durationMinutes).Start, now, false);
        }
        return quote;
    }

    public static BookingPriceQuote PriceBooking(ServiceCatalogRecord? record, string service, DateOnly date,
        TimeOnly startTime, int durationMinutes, int bayCount, int vipBays = 0) => PricingRules.Calculate(service,
            record?.Pricing ?? PricingRules.Default(service), date, startTime, durationMinutes, bayCount,
            record?.Revision ?? 0, AppliesDeposit(record, durationMinutes, bayCount) ? record!.DepositType : "None",
            record?.DepositValue ?? 0, vipBays);

    private async Task<int> CountPricedVipBaysAsync(ServiceCatalogRecord? entry, string[]? ids, int bayCount, CancellationToken ct)
    {
        if (entry?.Pricing?.VipBayRate is null) { return 0; }
        if (ids is null || bayCount is < 1 or > 8 || ids.Length != bayCount || ids.Distinct().Count() != bayCount)
        { throw new ReservationValidationException("Choose the bays to include in the quote."); }
        var bays = (await GetServiceBaysAsync(entry.BookingService, entry, ct)).Where(bay => ids.Contains(bay.Id)).ToArray();
        if (bays.Length != bayCount)
        { throw new ReservationValidationException("Choose active bays offered by this service."); }
        return bays.Count(bay => bay.Service == "VIP");
    }

    internal static bool AppliesDeposit(ServiceCatalogRecord? record, int minutes, int bays) =>
        record is not null && (record.DepositMinimumMinutes is null && record.DepositMinimumBays is null
            || minutes >= record.DepositMinimumMinutes || bays >= record.DepositMinimumBays);

    private static decimal DepositForTotal(ServiceCatalogRecord? record, decimal total, int minutes, int bays) =>
        AppliesDeposit(record, minutes, bays) ? PricingRules.Deposit(total, record!.DepositType, record.DepositValue) : 0;

    private DateTime DepositDeadline(string service, DateTime start, DateTimeOffset now, bool package)
    {
        for (var minutes = 60; minutes > 0; minutes--)
        {
            var candidate = now.AddMinutes(minutes);
            if ((package ? candidate.UtcDateTime.AddHours(1) : CalculateReviewDeadline(service, candidate)) <= start)
            { return candidate.UtcDateTime; }
        }
        throw new ReservationValidationException("Choose a later session to allow time for the deposit and staff review.");
    }

    public static string QuoteKey(BookingPriceQuote quote, string service, string? entryId, DateOnly date,
        TimeOnly time, int duration, int bayCount) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { quote, service, entryId, date, time, duration, bayCount })));

    private BookingPriceQuote ValidateQuote(ServiceCatalogRecord? entry, SubmitReservationRequest request, int bayCount, int vipBays = 0)
    {
        var quote = PriceBooking(entry, request.Service, request.Date, request.StartTime, request.DurationMinutes, bayCount, vipBays);
        if (request.Service != "WholeShop" && !policy.Value.ReservationDepositsEnabled)
        { quote = quote with { DepositAmount = 0 }; }
        var key = QuoteKey(quote, request.Service, request.ServiceEntryId, request.Date, request.StartTime, request.DurationMinutes, bayCount);
        if ((quote.DepositAmount > 0 && request.Service != "WholeShop" || !string.IsNullOrEmpty(request.QuoteKey))
            && !string.Equals(request.QuoteKey, key, StringComparison.Ordinal))
        { throw new ReservationValidationException("The quote changed. Review the updated price and submit again."); }
        return quote;
    }
}
