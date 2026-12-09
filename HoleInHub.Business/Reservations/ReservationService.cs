using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HoleInHub.Data.Reservations;
using HoleInHub.Data.Services;
using Microsoft.Extensions.Options;
namespace HoleInHub.Business.Reservations;

public sealed record BookingReviewWindows(DateTime? Regular, DateTime? VipAndCoaching, DateTime WholeShop);
public sealed record ReservationNotificationProgress(ReservationBatchCursor? Reminders, ReservationBatchCursor? ReviewAlerts);
public sealed record CustomerReservationPage(string Filter, int Page, int PageCount,
    IReadOnlyDictionary<string, long> Counts, IReadOnlyList<ReservationDto> Items);

public sealed partial class ReservationService(ReservationPersistence persistence, OutboxPersistence outbox, IOptions<ReservationPolicy> policy, TimeProvider? clock = null, HoleInHub.Business.Settings.OperationalSettings? settings = null, ServiceCatalogPersistence? serviceCatalog = null)
{
    private ReservationPolicy? runtimePolicy;
    private ReservationPolicy effectivePolicy => runtimePolicy ?? policy.Value;
    private async Task LoadOperationalPolicyAsync(CancellationToken ct)
    {
        if (settings is not null) { runtimePolicy = await settings.PolicyAsync(ct); }
    }
    public async Task<IReadOnlyList<ResourceDto>> GetCatalogAsync(CancellationToken ct) => (await persistence.CatalogAsync(ct)).Select(MapResource).ToArray();
    public async Task<(string[] Services, string[] Bays)> PopularChoicesAsync(HoleInHub.Business.Services.IServiceCatalog catalog, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var bookings = await persistence.ReadCompletedSelectionsAsync(now.AddDays(-30), now, ct);
        var services = (await catalog.GetActiveAsync(ct)).ToDictionary(s => s.Id, s => s.Title);
        var bays = (await GetCatalogAsync(ct)).ToDictionary(b => b.Id, b => b.Name);
        static string[] Leaders(IEnumerable<string> selections, Dictionary<string, string> names)
        {
            var ranked = selections.Where(names.ContainsKey).GroupBy(id => id).OrderByDescending(g => g.Count()).ToArray();
            return ranked.TakeWhile(g => g.Count() == ranked[0].Count()).Select(g => names[g.Key]).Order().ToArray();
        }
        return (Leaders(bookings.Select(b => b.Service), services), Leaders(bookings.SelectMany(b => b.Bays), bays));
    }
    public async Task<ResourceDto[]> GetRentalBaysAsync(string? entryId, CancellationToken ct)
    {
        var bays = (await GetCatalogAsync(ct)).Where(bay => SeasonalRental.Includes(entryId, bay.Service)).ToArray();
        return entryId == SeasonalRental.Vip && bays.Length != 2 ? [] : bays;
    }
    public async Task<Dictionary<int, string[]>> GetBayDayAsync(DateOnly date, string service, CancellationToken ct, string? serviceEntryId = null)
    {
        var entry = await ResolveBookingServiceAsync(service, serviceEntryId, ct);
        var midnight = DashboardMetrics.Utc(date);
        await LoadOperationalPolicyAsync(ct);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var earliestStart = effectivePolicy.HasReviewWindow ? CalculateReviewDeadline(service, now) : (DateTime?)null;
        var occupancy = await persistence.ReadBayOccupancyAsync(midnight, midnight.AddDays(1), now.UtcDateTime, ct);
        var bays = await GetServiceBaysAsync(service, entry, ct);
        var vipStart = entry?.Pricing?.VipBayRate is not null && earliestStart.HasValue
            ? CalculateReviewDeadline("VIP", now) : earliestStart;
        var slots = new Dictionary<int, string[]>();
        for (var minute = ReservationRules.OpeningHour(date.DayOfWeek) * 60; minute < 1440; minute += 30)
        {
            var start = midnight.AddMinutes(minute);
            if (earliestStart is null || start < earliestStart.Value) { slots[minute] = []; continue; }
            var overlaps = occupancy.Where(row => row.StartUtc < start.AddMinutes(30) && row.EndUtc > start).ToArray();
            slots[minute] = bays.Where(bay => (bay.Service != "VIP" || start >= vipStart)
                && !overlaps.Any(row => row.ResourceIds.Length == 0 || row.ResourceIds.Contains(bay.Id)))
                .Select(bay => bay.Id).ToArray();
        }
        return slots;
    }

    public async Task<IReadOnlyList<AvailabilityDto>> GetAvailabilityAsync(DateOnly date, TimeOnly startTime, int durationMinutes,
        string service, CancellationToken ct, string? serviceEntryId = null, bool enforceStaffReview = false)
    {
        var entry = await ResolveBookingServiceAsync(service, serviceEntryId, ct);
        var (start, end) = PreviewServiceInterval(entry, date, startTime, durationMinutes, service);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        BookingRules.ValidateLeadTime(service, start, now);
        if (enforceStaffReview)
        {
            await LoadOperationalPolicyAsync(ct);
            GetReviewDeadline(service, start, now);
        }
        var occupied = await persistence.OccupiedAsync(start, end, ct, now.UtcDateTime);
        var coachAvailable = !RequiresCoach(service) || (await persistence.AvailableCoachesAsync(start, end, now.UtcDateTime, ct, serviceEntryId: serviceEntryId ?? service)).Count > 0;
        var bays = service == "WholeShop" ? await GetRentalBaysAsync(serviceEntryId, ct)
            : await GetServiceBaysAsync(service, entry, ct);
        var vipEligible = entry?.Pricing?.VipBayRate is null || (enforceStaffReview
            ? effectivePolicy.HasReviewWindow && CalculateReviewDeadline("VIP", now) <= start
            : ReviewClock.AddMinutes(now, BookingRules.ReviewMinutes("VIP")) <= start);
        return bays
            .Select(bay => new AvailabilityDto(bay, coachAvailable && !occupied.Contains(bay.Id) && (bay.Service != "VIP" || vipEligible))).ToArray();
    }

    private async Task<ResourceDto[]> GetServiceBaysAsync(string service, ServiceCatalogRecord? entry, CancellationToken ct) =>
        (await GetCatalogAsync(ct)).Where(bay => entry?.AllowedBayIds?.Contains(bay.Id)
            ?? bay.Service == BookingRules.ResourceService(service)).ToArray();
    public Task<ReservationDto> SubmitAsync(SubmitReservationRequest request, string accountId, string verifiedEmail, CancellationToken ct, string? guestSessionHash = null, string? accessTokenHash = null, bool demoAllowed = false, string? encryptedReceipt = null, string? encryptedDepositReceipt = null) =>
        SubmitCoreAsync(request, accountId, verifiedEmail, ct, guestSessionHash, accessTokenHash, demoAllowed, encryptedReceipt, null, null, "Customer", encryptedDepositReceipt);

    private async Task<ReservationDto> SubmitCoreAsync(SubmitReservationRequest request, string accountId, string verifiedEmail, CancellationToken ct,
        string? guestSessionHash, string? accessTokenHash, bool demoAllowed, string? encryptedReceipt, string? staffSource, string? customerProfileId, string actor,
        string? encryptedDepositReceipt = null)
    {
        if (string.IsNullOrWhiteSpace(accountId) || (staffSource is null || verifiedEmail.Length > 0) &&
            (!System.Net.Mail.MailAddress.TryCreate(verifiedEmail, out var address) || address.Address != verifiedEmail))
        {
            throw new ReservationValidationException("Verify your email before submitting a request.");
        }

        await LoadOperationalPolicyAsync(ct);
        ValidateDetails(request, demoAllowed);
        var hash = Fingerprint(request, verifiedEmail);
        if (staffSource is not null) { hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { hash, staffSource, customerProfileId }))); }
        var prior = await persistence.ByKeyAsync(accountId, request.IdempotencyKey, ct);
        if (prior != null)
        {
            if (prior.SubmissionHash != hash && !MatchesLegacyGuestCount(prior, request, verifiedEmail))
            { throw new ReservationValidationException("This submission key was already used for another request. Reload the form."); }
            return Map(prior);
        }
        var entry = await ResolveBookingServiceAsync(request.Service, request.ServiceEntryId, ct);
        if (request.Service == "KpgaGroup" &&
            request.ClassSessionId?.StartsWith("PKG-", StringComparison.Ordinal) != true)
        { throw new ReservationValidationException("Choose a published lesson package to register.", nameof(request.ClassSessionId)); }
        var package = request.ClassSessionId?.StartsWith("PKG-", StringComparison.Ordinal) == true
            ? (await persistence.PackagesAsync(request.ServiceEntryId ?? request.Service, ct)).SingleOrDefault(x => x.PackageId == request.ClassSessionId)
                ?? throw new ReservationValidationException("This package has closed. Choose another schedule.")
            : null;
        if (entry?.JuniorOnly == true && package?.ClassSessionIds.Length != 4)
        { throw new ReservationValidationException("Choose a Junior Golf Program package with four classes.", nameof(request.ClassSessionId)); }
        ClassSessionRecord? session = null;
        if (package != null)
        {
            if (!SharedClassesEnabled) { throw new ReservationValidationException("Package enrollment is closed."); }
            session = await persistence.ClassAsync(package.ClassSessionIds[0], ct) ?? throw new ReservationValidationException("Choose an available package.");
        }
        else if (request.ClassSessionId != null) { session = await AvailableFamilyClassAsync(request, ct); }
        var learnerPrice = package?.PricePerLearner ?? session?.PricePerLearner;
        var automaticBay = session is null && BookingRules.AssignsSingleBay(request.Service, entry?.CustomerSelectsBays);
        if (session is null) { ValidateBaySelection(request, automaticBay); }
        ValidateServiceCapacity(entry, request.Attendees);
        var vipBays = await CountPricedVipBaysAsync(entry, request.ResourceIds, request.ResourceIds.Length, ct);
        var reviewService = vipBays > 0 ? "VIP" : request.Service;
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        effectivePolicy.ValidateCoverage(new DateTimeOffset(now), BookingRules.ReviewMinutes(reviewService));
        var (start, end) = session is null ? PreviewServiceInterval(entry, request.Date, request.StartTime, request.DurationMinutes, request.Service) : (session.StartUtc, session.EndUtc);
        var quote = session is null ? ValidateQuote(entry, request, automaticBay ? 1 : request.ResourceIds.Length, vipBays) : null;
        BookingRules.ValidateWindow(reviewService, start, new DateTimeOffset(now));
        if (start <= now)
        {
            throw new ReservationValidationException("Choose a future reservation time.");
        }

        var reviewDeadline = package != null ? now.AddHours(1) : GetReviewDeadline(reviewService, start, new DateTimeOffset(now));
        var reviewStart = package != null ? now : request.Service == "WholeShop" ? (DateTime?)null : ReviewClock.AddMinutes(new DateTimeOffset(now), 0, effectivePolicy);
        var alertMinutes = reviewService == "Regular" ? new[] { 15, 25 } : new[] { 30, 50 };
        var deposit = quote?.DepositAmount ?? 0;
        if (session is not null && policy.Value.ReservationDepositsEnabled)
        {
            ClassSessionRecord?[] sessions = package is null ? [session] : await Task.WhenAll(package.ClassSessionIds.Select(id => persistence.ClassAsync(id, ct)));
            if (sessions.Any(lesson => lesson is null)) { throw new ReservationValidationException("Choose an available package."); }
            deposit = PackageDeposit(entry, learnerPrice!.Value * request.Attendees, sessions);
            var packageQuote = new BookingPriceQuote(learnerPrice.Value * request.Attendees, deposit, entry?.Revision ?? 0, []);
            if (deposit > 0 && request.QuoteKey != QuoteKey(packageQuote, request.Service, request.ServiceEntryId,
                request.Date, request.StartTime, request.DurationMinutes, 1))
            { throw new ReservationValidationException("The quote changed. Review the updated price and submit again."); }
        }
        DateTime? depositDeadline = null;
        if (deposit > 0)
        {
            if (request.Service != "WholeShop")
            { depositDeadline = DepositDeadline(reviewService, start, new DateTimeOffset(now), package is not null); }
            else if (policy.Value.ReservationDepositsEnabled)
            { depositDeadline = reviewDeadline; }
        }
        if (depositDeadline.HasValue) { reviewStart = null; }
        var record = new ReservationRecord
        {
            ClassSessionId = session?.ClassSessionId,
            PackageId = package?.PackageId,
            PricePerLearner = learnerPrice,
            BookingSource = staffSource,
            PolicyVersion = request.Participants.Length == 0 ? 2 : 1,
            EmailVerificationId = guestSessionHash,
            AccessTokenHash = accessTokenHash,
            Participants = request.Participants.Select(x => new ParticipantRecord { ResourceId = x.ResourceId, Players = x.Players, NonPlayers = x.NonPlayers }).ToArray(),
            RentalTotal = quote?.Total ?? learnerPrice * request.Attendees,
            DepositAmount = deposit > 0 ? deposit : null,
            DepositDeadlineUtc = depositDeadline,
            DemoDepositCheckout = staffSource is null && depositDeadline.HasValue && policy.Value.DemoDepositCheckoutEnabled,
            PaymentStatus = request.Service == "WholeShop" || depositDeadline.HasValue ? "AwaitingDeposit" : "NotRequired",
            AccountId = accountId,
            Email = verifiedEmail,
            ReservationId = $"HIH-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}",
            Service = request.Service,
            RentalTitle = SeasonalRental.IsPackage(entry?.Id) ? entry!.Title : null,
            ServiceEntryId = entry?.Id ?? request.ServiceEntryId,
            ServiceRevision = entry?.Revision,
            StartUtc = start,
            EndUtc = end,
            CreatedUtc = now,
            ReviewDeadlineUtc = reviewDeadline,
            ReviewStartsUtc = reviewStart,
            ReviewAlertsUtc = reviewStart.HasValue ? alertMinutes.Select(minutes => package != null ? now.AddMinutes(minutes) : ReviewClock.AddMinutes(new DateTimeOffset(now), minutes, effectivePolicy)).ToArray() : null,
            ResourceIds = session?.ResourceIds ?? (automaticBay ? [] : request.ResourceIds),
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Phone = HoleInHub.Business.Accounts.ContactRules.PhoneDigits(request.Phone),
            Attendees = request.Attendees,
            ContactBirthdate = request.ContactBirthdate,
            ContactAddress = request.ContactAddress?.Trim(),
            NonPlayerGuests = entry?.Pricing?.VipBayRate is not null && request.Participants.Length == 0
                ? request.NonPlayerGuests ?? 0 : request.NonPlayerGuests,
            Notes = request.Notes?.Trim() ?? "",
            PrivacyAccepted = request.PrivacyAccepted,
            IdempotencyKey = request.IdempotencyKey,
            SubmissionHash = hash,
            History = [new HistoryRecord { EventType = "SubmissionCreated", ReservationStatus = "Pending", Status = "Pending", AtUtc = now, Actor = actor }]
        };
        if (session is not null) { (record.Learners, record.Guardians) = BuildFamilyRoster(request, entry?.JuniorOnly == true); }
        try
        {
            var saved = await persistence.InsertAsync(record, ct, depositDeadline.HasValue ? encryptedDepositReceipt : encryptedReceipt,
                customerProfileId, validateCapacity: (booking, bays) =>
                {
                    if (entry?.Pricing?.VipBayRate is not null && bays.Count(bay => bay.Service == "VIP") != vipBays)
                    { throw new ReservationValidationException("A bay type changed. Review the updated price before submitting."); }
                    ValidateStoredCapacity(booking, bays);
                },
                requireCoach: RequiresCoach(request.Service), automaticBay: automaticBay
                    ? bay => FitsSingleBay(MapResource(bay), request.Attendees, request.NonPlayerGuests) : null,
                verifiedEmail: staffSource is null ? verifiedEmail : null);
            if (saved.SubmissionHash != hash) { throw new ReservationValidationException("This submission key was already used for another request."); }
            return Map(saved);
        }
        catch (HoleInHub.Data.Customers.CustomerProfileConflictException error) { throw new ReservationValidationException(error.Message); }
        catch (AllocationConflictException e) when (e.SessionUnavailable && request.Service == "WholeShop")
        { throw new ReservationValidationException(BookingRules.WholeShopUnavailable, nameof(request.StartTime), availabilityChanged: true); }
        catch (AllocationConflictException e) when (e.SessionUnavailable && automaticBay)
        { throw new ReservationValidationException(BookingRules.NoBayFitsGroup, nameof(request.StartTime), availabilityChanged: true); }
        catch (AllocationConflictException e)
        {
            throw new ReservationValidationException(e.Message, e.SessionUnavailable ? nameof(request.ResourceIds) : null,
            availabilityChanged: e.SessionUnavailable, customerBookingLimit: e.CustomerBookingLimit);
        }
    }
    private static string Fingerprint(SubmitReservationRequest request, string email)
    {
        request.Email = email;
        request.Participants = request.Participants.OrderBy(x => x.ResourceId).ToArray();
        request.ResourceIds = request.ResourceIds.Order().ToArray();
        var quoteKey = request.QuoteKey;
        request.QuoteKey = null;
        try { return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request)))); }
        finally { request.QuoteKey = quoteKey; }
    }
    private static bool MatchesLegacyGuestCount(ReservationRecord prior, SubmitReservationRequest request, string email)
    {
        if (prior.NonPlayerGuests.HasValue || request.NonPlayerGuests != 0) { return false; }
        request.NonPlayerGuests = null;
        try { return prior.SubmissionHash == Fingerprint(request, email); }
        finally { request.NonPlayerGuests = 0; }
    }

    public async Task<ReservationDto?> FindSubmittedAsync(SubmitReservationRequest request, string owner, string email, bool demoAllowed, CancellationToken ct)
    {
        ValidateDetails(request, demoAllowed);
        var prior = await persistence.ByKeyAsync(owner, request.IdempotencyKey, ct);
        if (prior == null) { return null; }
        if (prior.SubmissionHash != Fingerprint(request, email) && !MatchesLegacyGuestCount(prior, request, email))
        { throw new ReservationValidationException("This submission was already received with different details. Start a new request to make another booking."); }
        return Map(prior);
    }
    private void ValidateDetails(SubmitReservationRequest request, bool demoAllowed)
    {
        if (request.Service is not ("Regular" or "VIP" or "PhilippineCoach" or "KpgaPro" or "KpgaGroup" or "WholeShop"))
        {
            throw new ReservationValidationException("Choose a listed experience.");
        }
        if (BookingRules.IsIndividualCoaching(request.Service) && request.Attendees != 1)
        { throw new ReservationValidationException("Individual coaching is limited to one guest.", nameof(request.Attendees)); }
        if (request.NonPlayerGuests is int visitors && (visitors < 0 || visitors >= request.Attendees))
        { throw new ReservationValidationException("Include at least one player in the total guest count.", nameof(request.NonPlayerGuests)); }

        if (request.Service == "WholeShop" && !policy.Value.ReservationDepositsEnabled && (!demoAllowed || !effectivePolicy.DemoPaymentsEnabled))
        {
            throw new ReservationValidationException("Whole-shop online checkout is not enabled. Please contact the venue.");
        }
        if (request.ClassSessionId is not null)
        {
            if (request.Service != "KpgaGroup" || string.IsNullOrWhiteSpace(request.ClassSessionId) || request.ClassSessionId.Length > 100
                || request.ResourceIds is not { Length: 0 } || request.Participants is not { Length: 0 } || request.Learners is not { Length: >= 1 and <= 8 })
            { throw new ReservationValidationException("Choose a published KPGA Group class and enter its learners."); }
            request.Attendees = request.Learners.Length;
        }
        else if (request.Learners is not null || request.Guardians is not null)
        { throw new ReservationValidationException("Choose a published class before adding learners."); }

        if (!HoleInHub.Business.Accounts.ContactRules.IsName(request.FirstName) || !HoleInHub.Business.Accounts.ContactRules.IsName(request.LastName))
        {
            throw new ReservationValidationException(HoleInHub.Business.Accounts.ContactRules.NameError);
        }
        if (!HoleInHub.Business.Accounts.ContactRules.IsPhone(request.Phone))
        {
            throw new ReservationValidationException(HoleInHub.Business.Accounts.ContactRules.PhoneError);
        }
        if (Accounts.ContactRules.BirthdateError(request.ContactBirthdate, clock ?? TimeProvider.System, adultRequired: true) is string birthdateError)
        { throw new ReservationValidationException(birthdateError, nameof(request.ContactBirthdate)); }
        if (request.ContactAddress?.Length > 250) { throw new ReservationValidationException("Use up to 250 characters for your address.", nameof(request.ContactAddress)); }
        if (!request.PrivacyAccepted || request.Notes?.Length > 1000 || request.ResourceIds == null || request.ResourceIds.Length > 8 || request.ResourceIds.Distinct().Count() != request.ResourceIds.Length || request.ResourceIds.Any(string.IsNullOrWhiteSpace) || request.Participants == null || string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 100)
        {
            throw new ReservationValidationException("Complete your contact details, consent, and bay selection.");
        }

        if (request.Participants.Length > 0)
        {
            var attendees = request.Participants.Sum(x => (long)x.Players + x.NonPlayers);
            if (attendees is < 1 or > int.MaxValue) { throw new ReservationValidationException("Enter valid guest counts."); }
            request.Attendees = (int)attendees;
        }
        else if (request.Attendees < 1) { throw new ReservationValidationException("Enter at least one guest."); }
    }

    private static void ValidateBaySelection(SubmitReservationRequest request, bool automaticBay)
    {
        if (automaticBay && request.Participants.Length > 0)
        { throw new ReservationValidationException("Enter a total guest count for automatic bay assignment.", nameof(request.Attendees)); }
        if (!automaticBay && request.Service != "WholeShop" && request.ResourceIds.Length == 0)
        { throw new ReservationValidationException("Select at least one available bay.", nameof(request.ResourceIds)); }
    }
    public async Task ValidateSubmissionAsync(SubmitReservationRequest request, bool demoAllowed, CancellationToken ct)
    {
        await LoadOperationalPolicyAsync(ct);
        ValidateDetails(request, demoAllowed);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var entry = await ResolveBookingServiceAsync(request.Service, request.ServiceEntryId, ct);
        var vipBays = await CountPricedVipBaysAsync(entry, request.ResourceIds, request.ResourceIds.Length, ct);
        var reviewService = vipBays > 0 ? "VIP" : request.Service;
        effectivePolicy.ValidateCoverage(now, BookingRules.ReviewMinutes(reviewService));
        if (request.ClassSessionId is not null)
        {
            BuildFamilyRoster(request, entry?.JuniorOnly == true);
            var session = await AvailableFamilyClassAsync(request, ct);
            ValidateServiceCapacity(entry, request.Attendees);
            BookingRules.ValidateWindow(request.Service, session.StartUtc, now);
            if (!request.ClassSessionId.StartsWith("PKG-", StringComparison.Ordinal)) { GetReviewDeadline(request.Service, session.StartUtc, now); }
            return;
        }
        if (request.Service == "KpgaGroup")
        { throw new ReservationValidationException("Choose a published lesson package to register."); }
        var automaticBay = BookingRules.AssignsSingleBay(request.Service, entry?.CustomerSelectsBays);
        ValidateBaySelection(request, automaticBay);
        ValidateServiceCapacity(entry, request.Attendees);
        var (start, _) = PreviewServiceInterval(entry, request.Date, request.StartTime, request.DurationMinutes, request.Service);
        BookingRules.ValidateWindow(reviewService, start, now);
        GetReviewDeadline(reviewService, start, now);
        var available = await GetAvailabilityAsync(request.Date, request.StartTime, request.DurationMinutes, request.Service, ct, request.ServiceEntryId);
        if (request.Service == "WholeShop" && (available.Count == 0 || available.Any(bay => !bay.Available)))
        { throw new ReservationValidationException(BookingRules.WholeShopUnavailable, nameof(request.StartTime), availabilityChanged: true); }
        if (available.All(bay => !bay.Available))
        { throw new ReservationValidationException(RequiresCoach(request.Service) ? CoachUnavailable : BookingRules.NoBaysAvailable, nameof(request.StartTime), availabilityChanged: true); }
        if (automaticBay)
        {
            var assigned = available.FirstOrDefault(bay => bay.Available && FitsSingleBay(bay.Resource, request.Attendees, request.NonPlayerGuests));
            if (assigned is null)
            { throw new ReservationValidationException(BookingRules.NoBayFitsGroup, nameof(request.StartTime)); }
            ValidateBookingCapacity(request.Service, [assigned.Resource], request.Attendees, request.Participants);
            ValidateQuote(entry, request, 1);
            return;
        }
        if (request.ResourceIds.Any(id => !available.Any(x => x.Resource.Id == id && x.Available)) ||
            (request.Service == "WholeShop" && available.Count != request.ResourceIds.Length))
        {
            throw new ReservationValidationException("Your selected bays are unavailable. Choose another time or bay before submitting.", nameof(request.ResourceIds), availabilityChanged: true);
        }
        ValidateQuote(entry, request, request.ResourceIds.Length, vipBays);
        var selected = available.Where(bay => request.ResourceIds.Contains(bay.Resource.Id)).Select(bay => bay.Resource).ToArray();
        BookingRules.ValidateGuests(request.Service, selected, request.Attendees);
        var nonPlayers = entry?.Pricing?.VipBayRate is not null && request.Participants.Length == 0
            ? request.NonPlayerGuests ?? 0 : request.NonPlayerGuests;
        var participants = nonPlayers is int visitors && request.Participants.Length == 0
            ? DistributeGuests(selected, request.Attendees, visitors) : request.Participants;
        ValidateBookingCapacity(request.Service, selected, request.Attendees, participants, allowEmptyBays: nonPlayers.HasValue);
    }

    private static bool FitsSingleBay(ResourceDto bay, int attendees, int? nonPlayerGuests) =>
        attendees <= bay.MaxTotalGuests && (nonPlayerGuests is not int visitors ||
            (visitors >= 0 && visitors < attendees && visitors <= (bay.MaxNonPlayers ?? bay.MaxTotalGuests) &&
                attendees - visitors <= bay.MaxPlayers));

    private static void ValidateServiceCapacity(ServiceCatalogRecord? entry, int attendees)
    {
        if (entry?.MaxPax is int capacity && attendees > capacity)
        { throw new ReservationValidationException($"This service allows up to {capacity} guests per booking."); }
    }
    public async Task<ReservationContactDto?> GetLatestContactAsync(string accountId, CancellationToken ct)
    {
        var record = await persistence.LatestOwnedAsync(accountId, ct);
        return record == null ? null : new(record.FirstName, record.LastName, record.Phone);
    }
    public async Task<CustomerReservationPage> GetOwnedHistoryAsync(string accountId, string? view, int page, CancellationToken ct)
    {
        var history = await persistence.OwnedHistoryAsync(accountId, view, page, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, ct);
        return new(history.Filter, history.Page, history.PageCount, history.Counts, history.Items.Select(Map).ToArray());
    }

    public async Task<IReadOnlyList<ReservationDto>> GetOwnedTransactionsAsync(string accountId, CancellationToken ct) =>
        (await persistence.OwnedTransactionsAsync(accountId, ct)).Select(Map).ToArray();
    public async Task<ReservationDto?> GetOwnedAsync(string accountId, string id, CancellationToken ct)
    {
        var record = await persistence.OwnedAsync(accountId, id, ct);
        return record is null ? null : await MapWithClassCoachAsync(record, ct);
    }
    public async Task<ReservationNotificationProgress> ProcessPendingAsync(CancellationToken ct, ReservationNotificationProgress? progress = null)
    {
        await LoadOperationalPolicyAsync(ct);
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        await persistence.ExpireAsync(now, effectivePolicy.StaffEmails, ct);
        await persistence.MarkOverdueAsync(now, effectivePolicy.StaffEmails, ct);
        var reminders = await persistence.UpcomingRemindersAsync(now, progress?.Reminders, ct);
        foreach (var reservation in reminders)
        {
            if (ReservationReminderPolicy.Create(reservation, now) is { } reminder)
            {
                await outbox.EnqueueAsync(reminder, ct);
            }
        }
        var reviews = await persistence.PendingReviewAlertsAsync(now, progress?.ReviewAlerts, ct);
        foreach (var record in reviews)
        {
            var alerts = record.ReviewAlertsUtc ?? ((record.ReviewDeadlineUtc - record.CreatedUtc).TotalMinutes > 30 ? new[] { 30, 50 } : new[] { 15, 25 }).Select(minutes => record.CreatedUtc.AddMinutes(minutes)).ToArray();
            for (var index = 0; index < alerts.Length; index++)
            {
                var minutes = record.ReviewAlertsUtc is null ? (int)(alerts[index] - record.CreatedUtc).TotalMinutes
                    : record.Service == "Regular" ? new[] { 15, 25 }[index] : new[] { 30, 50 }[index];
                if (alerts[index] <= now && record.ReviewDeadlineUtc > now && (index == alerts.Length - 1 || now < alerts[index + 1]))
                {
                    foreach (var recipient in effectivePolicy.StaffEmails)
                    {
                        await outbox.EnqueueAsync(new OutboxRecord { Id = $"{record.Id}:review{minutes}:{recipient}", Recipient = recipient, Subject = $"Pending request: {record.Reference}", Body = $"Request {record.Reference} is awaiting review. Review deadline: {record.ReviewDeadlineUtc:O}.", DueUtc = now, ReservationId = record.Id, RequiredStatus = "Pending" }, ct);
                    }
                }
            }
        }
        // Continue past rows already queued on later polls. A short batch ends the sweep.
        return new(
            reminders.Count == ReservationPersistence.LifecycleBatchSize ? new(reminders[^1].StartUtc, reminders[^1].Id) : null,
            reviews.Count == ReservationPersistence.LifecycleBatchSize ? new(reviews[^1].ReviewDeadlineUtc, reviews[^1].Id) : null);
    }
    public async Task<BookingReviewWindows> GetBookingReviewWindowsAsync(CancellationToken ct)
    {
        await LoadOperationalPolicyAsync(ct);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return new(
            effectivePolicy.HasReviewWindow ? CalculateReviewDeadline("Regular", now) : null,
            effectivePolicy.HasReviewWindow ? CalculateReviewDeadline("VIP", now) : null,
            CalculateReviewDeadline("WholeShop", now));
    }

    private DateTime CalculateReviewDeadline(string service, DateTimeOffset now) =>
        service == "WholeShop" ? now.UtcDateTime.AddMinutes(BookingRules.ReviewMinutes(service))
            : ReviewClock.AddMinutes(now, BookingRules.ReviewMinutes(service), effectivePolicy);

    private DateTime GetReviewDeadline(string service, DateTime start, DateTimeOffset now)
    {
        var deadline = CalculateReviewDeadline(service, now);
        if (start < deadline)
        {
            throw new ReservationValidationException("Choose a session after the staff review window finishes.");
        }
        return deadline;
    }
    public RentalQuoteDto GetDemoQuote(DateOnly date, TimeOnly time, int duration, bool demoAllowed)
    {
        if (!demoAllowed || !effectivePolicy.DemoPaymentsEnabled) { throw new ReservationValidationException("Checkout is unavailable."); }
        ReservationRules.PreviewInterval(date, time, duration, "WholeShop");
        var total = BookingRules.DemoRentalTotal(date, duration);
        return new RentalQuoteDto(total, total / 2);
    }
    public async Task<ReservationDto?> GetAccessAsync(string id, string hash, CancellationToken ct)
    {
        var record = await persistence.ByAccessAsync(id, hash, ct);
        return record is null ? null : await MapWithClassCoachAsync(record, ct);
    }
    public async Task<IReadOnlyList<ReservationDto>> GetReviewQueueAsync(CancellationToken ct,
        string filter = "all", DateOnly? day = null, bool bySession = false, int page = 0)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        DateTime? start = day.HasValue
            ? TimeZoneInfo.ConvertTimeToUtc(day.Value.ToDateTime(TimeOnly.MinValue), ReservationRules.Manila) : null;
        return (await persistence.ReviewQueueAsync(filter, now, start, bySession, ct, page)).Select(Map).ToArray();
    }

    public async Task<IReadOnlyList<ReservationDto>> GetExpiredRequestsAsync(DateOnly? day, CancellationToken ct, int page = 0, bool bySession = false)
    {
        if (day == DateOnly.MinValue) { throw new ReservationValidationException("Choose a valid session date."); }
        DateTime? start = day.HasValue
            ? TimeZoneInfo.ConvertTimeToUtc(day.Value.ToDateTime(TimeOnly.MinValue), ReservationRules.Manila) : null;
        return (await persistence.ExpiredRequestsAsync(start, start?.AddDays(1), ct, page, bySession)).Select(Map).ToArray();
    }
    public Task<bool> StaffRecordExistsAsync(string id, CancellationToken ct) => persistence.ExistsAsync(id, ct);

    public async Task<ReservationDto?> GetStaffAsync(string id, CancellationToken ct)
    {
        var record = await persistence.ByIdAsync(id, ct);
        return record is null ? null : await MapWithClassCoachAsync(record, ct);
    }
    public static bool IsReviewOverdue(ReservationDto booking, DateTime now) =>
        booking.Status == "Pending" && booking.Service != "WholeShop"
        && (booking.DepositDeadlineUtc == null || booking.PaymentStatus != "AwaitingDeposit") && booking.ReviewDeadlineUtc <= now;

    public static bool CanCancelOnline(ReservationDto booking, DateTime now) =>
        (booking.Status is "Pending" or "Confirmed") && booking.StartUtc >= now.AddHours(1)
        && (booking.Service != "WholeShop" || !booking.CancellationRequested);

    public async Task<bool> ReviewAsync(string id, string action, string actor, CancellationToken ct, string? reason = null,
        long? expectedRevision = null, string? rebookUrl = null, BayParticipants[]? participants = null)
    {
        if (action == "staff-cancel" && string.IsNullOrWhiteSpace(reason))
        {
            throw new ReservationValidationException("Enter a reason for cancelling on behalf of the customer.");
        }
        if (reason?.Length > 1000 || (action is "reject" or "keep" && string.IsNullOrWhiteSpace(reason)))
        {
            throw new ReservationValidationException("Enter a reason (up to 1,000 characters) for declining a booking or cancellation.");
        }
        try
        {
            await LoadOperationalPolicyAsync(ct);
            var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            return await persistence.TransitionAsync(id, action, actor, now, effectivePolicy.StaffEmails, ct, reason?.Trim() ?? "", expectedRevision, rebookUrl,
                requireCoach: PhilippineCoachSchedulesEnabled, confirmParticipants: (record, selected) => ConfirmParticipants(record, selected, participants, now));
        }
        catch (AllocationConflictException error) { throw new ReservationValidationException(error.Message); }
    }
    public async Task<bool> DemoPaymentAsync(string id, string outcome, bool demoAllowed, CancellationToken ct)
    {
        if (!demoAllowed || !effectivePolicy.DemoPaymentsEnabled || outcome is not ("success" or "failure" or "cancel"))
        {
            throw new ReservationValidationException("Checkout is unavailable.");
        }

        return await persistence.ApplyDemoPaymentAsync(id, outcome, "DEMO-" + id, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, ct);
    }
    private static AttendanceSnapshotDto? MapAttendance(HoleInHub.Data.Reservations.ReservationAttendanceSnapshot? state) => state is null ? null
        : new(state.Status, state.StartUtc, state.EndUtc, state.CheckedInUtc, state.CheckedOutUtc);
    private async Task<ReservationDto> MapWithClassCoachAsync(ReservationRecord record, CancellationToken ct)
    {
        var booking = Map(record);
        if (booking.ClassSessionId is not { } classId) { return booking; }
        var lesson = await persistence.ClassAsync(classId, ct);
        return lesson is null ? booking : booking with { CoachId = lesson.CoachId, CoachName = lesson.CoachName };
    }

    private static ReservationDto Map(ReservationRecord x) => new(x.Id, x.Reference, x.Service, x.Status, x.StartUtc, x.EndUtc, x.ReviewDeadlineUtc, x.ResourceIds, x.FirstName, x.LastName, x.Phone, x.Attendees, x.History.Select(h => new ReservationHistoryDto(h.Status, h.AtUtc, h.Actor, h.Reason)
    { AttendanceBefore = MapAttendance(h.AttendanceBefore), AttendanceAfter = MapAttendance(h.AttendanceAfter), AgreedVipPrice = h.AgreedVipPrice }).ToArray(), x.Notes)
    {
        PolicyVersion = x.PolicyVersion,
        ClassSessionId = x.ClassSessionId,
        PricePerLearner = x.PricePerLearner,
        Learners = x.Learners?.Select(l => new FamilyLearnerDto(l.Id, l.Name, l.AgeCategory == "Minor" ? "Under18" : "Adult", l.GuardianId, l.State, l.Attendance)).ToArray() ?? [],
        Guardians = x.Guardians?.Select(g => new FamilyGuardianDto(g.Id, g.Name, g.Relationship)).ToArray() ?? [],
        PackageSeats = x.PackageSeats?.Select(s => new PackageSeatView(s.SessionId, x.PackageDates!.First(d => d.ClassSessionId == s.SessionId).StartUtc, s.LearnerId, s.State, s.Attendance)).ToArray() ?? [],
        PackageId = x.PackageId,
        PackageDates = x.PackageDates?.Select(d => d.StartUtc).ToArray() ?? [],
        NextClassReminderEnabled = x.NextClassReminderBase != null,
        NextClassReminderQueued = x.NextClassReminderQueued,
        RentalTitle = x.RentalTitle,
        ServiceEntryId = x.ServiceEntryId,
        Revision = x.Revision,
        CheckedInUtc = x.CheckedInUtc,
        CheckedOutUtc = x.CheckedOutUtc,
        ResourceNames = x.ResourceNames,
        Participants = x.Participants.Select(p => new BayParticipants { ResourceId = p.ResourceId, Players = p.Players, NonPlayers = p.NonPlayers }).ToArray(),
        NonPlayerGuests = x.NonPlayerGuests,
        PaymentReference = x.PaymentReference,
        CreatedUtc = x.CreatedUtc,
        PaymentStatus = x.PaymentStatus,
        ScheduleChange = x.ScheduleChange is { } proposal ? new(proposal.Id, proposal.Status, proposal.RequestedUtc,
            proposal.DecidedUtc, proposal.StartUtc, proposal.EndUtc, proposal.Reason, proposal.ResourceIds, proposal.ResourceNames)
        { Details = proposal.Details } : null,
        ReviewStartsUtc = x.ReviewStartsUtc,
        BookingSource = x.BookingSource,
        DemoDepositPaid = x.HasDemoDeposit(),
        CancelledUtc = x.Status == "Cancelled"
            ? x.History.LastOrDefault(entry => entry.EventType == "ReservationCancelled")?.AtUtc : null,
        RentalTotal = x.RentalTotal,
        DepositAmount = x.DepositAmount,
        VerifiedPosDepositAmount = x.PosDeposit?.Amount,
        StaffDepositPendingDelivery = x.PosDeposit?.StaffReceipt is { SentUtc: null } && x.PosDepositRefund is null
            && x.Status is not ("Cancelled" or "No-show"),
        VerifiedPosRefundAmount = x.PosDepositRefund?.Amount,
        RefundRecordedUtc = x.PosDepositRefund?.VerifiedUtc,
        RefundReference = x.PosDepositRefund?.RefundReference,
        DepositDeadlineUtc = x.DepositDeadlineUtc,
        DemoDepositCheckout = x.DemoDepositCheckout,
        CoachId = x.CoachId,
        ContactBirthdate = x.ContactBirthdate,
        ContactEmail = x.Email,
        ContactAge = x.ContactAge,
        ContactAddress = x.ContactAddress,
        CoachName = x.CoachName,
        CoachConfirmed = x.CoachConfirmed,
        CancellationRequested = x.CancellationRequested
    };
}
