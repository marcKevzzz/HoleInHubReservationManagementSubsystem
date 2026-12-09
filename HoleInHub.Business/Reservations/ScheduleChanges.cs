using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public sealed record RequestScheduleChange(string BookingId, long ExpectedRevision, string CommandId, DateOnly Date,
    TimeOnly StartTime, int DurationMinutes, string Reason)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ResourceIds { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SubmitReservationRequest? Edits { get; init; }
}
public sealed record ScheduleChangeDto(string Id, string Status, DateTime RequestedUtc, DateTime? DecidedUtc,
    DateTime StartUtc, DateTime EndUtc, string Reason, string[] ResourceIds, Dictionary<string, string> ResourceNames)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ReservationChangeDetails? Details { get; init; }
}

public sealed partial class ReservationService
{
    public async Task MoveStaffBookingAsync(string id, long revision, string commandId, DateOnly date, TimeOnly time,
        string actor, CancellationToken ct, string? resourceId = null, string? sourceResourceId = null,
        bool confirmVipUpgrade = false, decimal? agreedVipPrice = null)
    {
        if (revision < 0 || !Guid.TryParseExact(commandId, "N", out _) || string.IsNullOrWhiteSpace(actor))
        {
            throw new ReservationValidationException("Reload the schedule before moving this booking.");
        }
        var saved = await persistence.ByIdAsync(id, ct)
            ?? throw new ReservationValidationException("This booking is no longer available.");
        var booking = Map(saved);
        var payload = resourceId is null && sourceResourceId is null
            ? JsonSerializer.SerializeToUtf8Bytes(new { id, revision, commandId, date, time, actor })
            : JsonSerializer.SerializeToUtf8Bytes(new { id, revision, commandId, date, time, actor, resourceId, sourceResourceId });
        if (confirmVipUpgrade) { payload = JsonSerializer.SerializeToUtf8Bytes(new { payload = Convert.ToBase64String(payload), confirmVipUpgrade }); }
        if (agreedVipPrice is decimal agreedAmount)
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(new { payload = Convert.ToBase64String(payload), agreedVipPrice = agreedAmount.ToString("G29", CultureInfo.InvariantCulture) });
        }
        var hash = Convert.ToHexString(SHA256.HashData(payload));
        var prior = saved.History.FirstOrDefault(entry => entry.CommandId == commandId);
        if (prior is not null)
        {
            if (prior.CommandHash != hash) { throw new ReservationValidationException("This move was submitted with different details. Reload the schedule."); }
            return;
        }
        if ((resourceId is not null || sourceResourceId is not null)
            && (string.IsNullOrWhiteSpace(resourceId) || !booking.ResourceIds.Contains(sourceResourceId)))
        {
            throw new ReservationValidationException("Choose a bay from this booking and an active bay of the same type.");
        }
        var target = resourceId is null ? null : (await GetCatalogAsync(ct)).FirstOrDefault(bay => bay.Id == resourceId);
        var offering = await ResolveBookingServiceAsync(booking.Service, booking.ServiceEntryId, ct, existingBooking: true);
        var assigned = target is not null && offering?.AllowedBayIds?.Contains(target.Id) == true;
        if (offering?.Pricing?.VipBayRate is not null && target is not null && sourceResourceId is not null)
        {
            var source = (await GetCatalogAsync(ct)).FirstOrDefault(bay => bay.Id == sourceResourceId);
            if (!assigned || source?.Service != target.Service)
            { throw new ReservationValidationException("Use the reservation change form to switch to a different bay type or service."); }
        }
        var upgrading = !assigned && target?.Service == "VIP" && booking.Service == "Regular";
        if (!assigned)
        { ValidateTimelineServiceChange(booking.Service, target?.Service ?? booking.Service, booking.ResourceIds.Length, confirmVipUpgrade); }
        if (upgrading && (agreedVipPrice is not decimal amount || amount <= 0 || decimal.Round(amount, 2) != amount))
        {
            throw new ReservationValidationException("Enter the agreed VIP total in pesos with up to two decimal places.");
        }
        var resources = booking.ResourceIds.Select(resource => resource == sourceResourceId ? resourceId! : resource).ToArray();
        var duration = (int)(booking.EndUtc - booking.StartUtc).TotalMinutes;
        var (start, end) = await PreviewBookingIntervalAsync(date, time, duration,
            upgrading ? "VIP" : booking.Service, ct, upgrading ? null : booking.ServiceEntryId, existingBooking: !upgrading);
        var destination = upgrading ? await ResolveBookingServiceAsync("VIP", null, ct, existingBooking: true) : offering;
        var vipBays = await CountPricedVipBaysAsync(destination, resources, resources.Length, ct);
        CheckDepositChange(booking, PriceBooking(destination, upgrading ? "VIP" : booking.Service, date, time, duration, resources.Length, vipBays));
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var proposal = new ScheduleChangeRecord { Id = commandId, PayloadHash = hash, StartUtc = start, EndUtc = end };
        try
        {
            await persistence.DecideScheduleChangeAsync(id, commandId, revision, true, resources, actor,
                upgrading ? $"Regular to VIP upgrade: {sourceResourceId} to {resourceId}. Staff confirmed customer agreement to VIP pricing." : "Moved on the staff timeline.",
                now.UtcDateTime, ct, proposal, upgrading, validateCapacity: ValidateStoredCapacity, validateSession: ValidateChangedSession,
                requireCoach: PhilippineCoachSchedulesEnabled, agreedVipPrice: agreedVipPrice);
        }
        catch (AllocationConflictException error) { throw new ReservationValidationException(error.Message); }
    }

    public static void ValidateTimelineServiceChange(string source, string destination, int bays, bool confirmed)
    {
        if (source == destination || source is "PhilippineCoach" or "KpgaPro" && destination == "Regular") { return; }
        if (source != "Regular" || destination != "VIP" || bays != 1)
        { throw new ReservationValidationException("Only single-bay Regular reservations can be upgraded to VIP."); }
        if (!confirmed) { throw new ReservationValidationException("Confirm the customer's agreement to VIP pricing before upgrading."); }
    }

    public static bool CanRequestScheduleChange(ReservationDto booking, DateTime now) =>
        booking.ClassSessionId is null && booking.PackageId is null &&
        booking.StartUtc >= now.AddHours(1) && CanMoveStaffBooking(booking, now);

    public static bool CanMoveStaffBooking(ReservationDto booking, DateTime now) => StaffMoveRestriction(booking, now) is null;

    public static bool SupportsReservationChange(string service) => service is "Regular" or "VIP" or "PhilippineCoach" or "KpgaPro";

    public async Task<IReadOnlyList<ResourceDto>> GetScheduleChangeBaysAsync(ReservationDto booking, CancellationToken ct)
    {
        var service = booking.ScheduleChange?.Details?.Service ?? booking.Service;
        var entryId = booking.ScheduleChange?.Details is { } details ? details.ServiceEntryId : booking.ServiceEntryId;
        var offering = await ResolveBookingServiceAsync(service, entryId, ct, existingBooking: true);
        return await GetServiceBaysAsync(service, offering, ct);
    }

    private static bool KeepsService(ReservationDto booking, string service, string? entryId) =>
        booking.Service == service && (booking.ServiceEntryId ?? booking.Service) == (entryId ?? service);

    private Task<HoleInHub.Data.Services.ServiceCatalogRecord?> ResolveChangedServiceAsync(ReservationDto booking, string service, string? entryId, CancellationToken ct)
    {
        if (!SupportsReservationChange(booking.Service) || !SupportsReservationChange(service))
        { throw new ReservationValidationException("Choose an eligible experience for this reservation change.", "Service"); }
        return ResolveBookingServiceAsync(service, entryId, ct, existingBooking: KeepsService(booking, service, entryId));
    }

    public async Task<BookingPriceQuote> GetReservationChangeQuoteAsync(ReservationDto booking, DateOnly date, TimeOnly time, int duration,
        string service, string? entryId, int bayCount, CancellationToken ct, string[]? resources = null)
    {
        var offering = await ResolveChangedServiceAsync(booking, service, entryId, ct);
        var (start, end) = PreviewServiceInterval(offering, date, time, duration, service);
        resources ??= booking.ResourceIds;
        var vipBays = await CountPricedVipBaysAsync(offering, resources, bayCount, ct);
        var quote = PriceBooking(offering, service, date, time, duration, bayCount, vipBays);
        return KeepsService(booking, service, entryId) && start == booking.StartUtc && end == booking.EndUtc
            && bayCount == booking.ResourceIds.Length && (offering?.Pricing?.VipBayRate is null || resources.ToHashSet().SetEquals(booking.ResourceIds))
            && (booking.AgreedVipPrice ?? booking.RentalTotal) is decimal total
            ? quote with { Total = total } : quote;
    }

    public async Task<IReadOnlyList<AvailabilityDto>> GetScheduleChangeAvailabilityAsync(
        ReservationDto booking, DateOnly date, TimeOnly time, int duration, CancellationToken ct, string? service = null, string? entryId = null)
    {
        if (string.IsNullOrEmpty(service)) { service = booking.Service; entryId = booking.ServiceEntryId; }
        var offering = await ResolveChangedServiceAsync(booking, service, entryId, ct);
        var (start, end) = PreviewServiceInterval(offering, date, time, duration, service);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var sameService = KeepsService(booking, service, entryId);
        if (!sameService || start != booking.StartUtc || end != booking.EndUtc)
        {
            await LoadOperationalPolicyAsync(ct);
            effectivePolicy.ValidateCoverage(now);
            GetReviewDeadline(service, start, now);
        }
        var occupied = await persistence.OccupiedAsync(start, end, ct, now.UtcDateTime, booking.Id);
        var coachAvailable = true;
        var coachId = sameService ? booking.CoachId : null;
        if (RequiresCoach(service) || coachId is not null)
        {
            var coaches = await persistence.AvailableCoachesAsync(start, end, now.UtcDateTime, ct,
                booking.Id, entryId ?? service, assigningExisting: false);
            coachAvailable = coaches.Any(coach => coachId is null || coachId == coach.Id);
        }
        return (await GetServiceBaysAsync(service, offering, ct))
            .Select(bay => new AvailabilityDto(bay, coachAvailable && !occupied.Contains(bay.Id))).ToArray();
    }

    private static string? StaffMoveRestriction(ReservationDto booking, DateTime now)
    {
        if (booking.StartUtc <= now) { return "This reservation has already started and cannot be moved."; }
        if (booking.Status != "Confirmed") { return "Only confirmed reservations can be moved."; }
        if (booking.Service is not ("Regular" or "VIP" or "PhilippineCoach" or "KpgaPro")) { return "Move published classes through the lesson schedule."; }
        if (booking.CancellationRequested) { return "Resolve the pending cancellation request before moving this reservation."; }
        return booking.ScheduleChange?.Status == "Pending" ? "Resolve the pending schedule change before moving this reservation." : null;
    }

    public async Task RequestScheduleChangeAsync(RequestScheduleChange command, string actor, CancellationToken ct)
    {
        if (command.ExpectedRevision < 0 || !Guid.TryParseExact(command.CommandId, "N", out _)
            || string.IsNullOrWhiteSpace(actor) || command.Reason.Length > 500)
        {
            throw new ReservationValidationException("Enter a reason of up to 500 characters and reload if this form is out of date.");
        }
        var requested = command.ResourceIds?.Order(StringComparer.Ordinal).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command with { ResourceIds = requested })));
        var saved = await persistence.ByIdAsync(command.BookingId, ct)
            ?? throw new ReservationValidationException("This booking is no longer available.");
        var prior = saved.History.FirstOrDefault(entry => entry.CommandId == command.CommandId);
        if (prior is not null)
        {
            if (prior.CommandHash != hash) { throw new ReservationValidationException("This form was submitted with different details. Reload the booking."); }
            return;
        }
        var booking = Map(saved);
        if (booking.ClassSessionId is not null || booking.PackageId is not null || booking.Service == "KpgaGroup")
        { throw new ReservationValidationException("Lesson registrations follow the published schedule."); }
        if (command.Edits is { } edits)
        {
            await RequestReservationChangeAsync(booking, command, edits, hash, actor, ct);
            return;
        }
        var (start, end) = await PreviewBookingIntervalAsync(command.Date, command.StartTime, command.DurationMinutes,
            booking.Service, ct, booking.ServiceEntryId, existingBooking: true);
        var quote = await GetReservationChangeQuoteAsync(booking, command.Date, command.StartTime, command.DurationMinutes,
            booking.Service, booking.ServiceEntryId, booking.ResourceIds.Length, ct, requested);
        var offering = await ResolveBookingServiceAsync(booking.Service, booking.ServiceEntryId, ct, existingBooking: true);
        if (offering?.Pricing?.VipBayRate is not null &&
            (await CountPricedVipBaysAsync(offering, requested ?? booking.ResourceIds, booking.ResourceIds.Length, ct)
                != await CountPricedVipBaysAsync(offering, booking.ResourceIds, booking.ResourceIds.Length, ct)))
        { throw new ReservationValidationException("Use the reservation change form to switch bay types and review the new price."); }
        CheckDepositChange(booking, quote);
        Dictionary<string, string> requestedNames = [];
        if (requested is not null)
        {
            var options = await GetScheduleChangeBaysAsync(booking, ct);
            requestedNames = options.Where(bay => requested.Contains(bay.Id)).ToDictionary(bay => bay.Id, bay => bay.Name);
            if (requested.Length == 0 || requested.Length != booking.ResourceIds.Length || requested.Length != requestedNames.Count)
            {
                throw new ReservationValidationException("Choose the same number of active bays for this service.", nameof(command.ResourceIds));
            }
        }
        if (start == booking.StartUtc && end == booking.EndUtc &&
            (requested is null || requested.SequenceEqual(booking.ResourceIds.Order(StringComparer.Ordinal))))
        {
            throw new ReservationValidationException("Choose a different time, duration or bay.",
                nameof(command.ResourceIds));
        }
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        await LoadOperationalPolicyAsync(ct);
        effectivePolicy.ValidateCoverage(now);
        GetReviewDeadline(booking.Service, start, now);
        var proposal = new ScheduleChangeRecord
        {
            Id = command.CommandId,
            PayloadHash = hash,
            StartUtc = start,
            EndUtc = end,
            ResourceIds = requested ?? [],
            ResourceNames = requestedNames,
            Reason = string.IsNullOrWhiteSpace(command.Reason) ? "No reason provided." : command.Reason.Trim(),
            RequestedUtc = now.UtcDateTime
        };
        try
        {
            await persistence.RequestScheduleChangeAsync(command.BookingId, command.ExpectedRevision, proposal, actor,
                current => CanRequestScheduleChange(Map(current), (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime), ct);
        }
        catch (AllocationConflictException error) { throw new ReservationValidationException(error.Message); }
    }

    private async Task RequestReservationChangeAsync(ReservationDto booking, RequestScheduleChange command,
        SubmitReservationRequest edits, string hash, string actor, CancellationToken ct)
    {
        if (booking.ClassSessionId is not null || !SupportsReservationChange(edits.Service))
        { throw new ReservationValidationException("Choose an eligible experience for this reservation change.", nameof(edits.Service)); }
        var offering = await ResolveChangedServiceAsync(booking, edits.Service, edits.ServiceEntryId, ct);
        var (start, end) = PreviewServiceInterval(offering, command.Date, command.StartTime, command.DurationMinutes, edits.Service);
        var sameService = KeepsService(booking, edits.Service, edits.ServiceEntryId);
        var sameTime = start == booking.StartUtc && end == booking.EndUtc;
        var firstName = edits.FirstName.Trim();
        var lastName = edits.LastName.Trim();
        var phone = edits.Phone.Trim();
        var address = edits.ContactAddress?.Trim();
        var email = edits.Email ?? booking.ContactEmail ?? "";
        var notes = edits.Notes?.Trim() ?? "";
        if (firstName != booking.FirstName && !Accounts.ContactRules.IsName(firstName))
        { throw new ReservationValidationException(Accounts.ContactRules.NameError, nameof(edits.FirstName)); }
        if (lastName != booking.LastName && !Accounts.ContactRules.IsName(lastName))
        { throw new ReservationValidationException(Accounts.ContactRules.NameError, nameof(edits.LastName)); }
        if (phone != booking.Phone && !Accounts.ContactRules.IsPhone(phone))
        { throw new ReservationValidationException(Accounts.ContactRules.PhoneError, nameof(edits.Phone)); }
        if (edits.ContactBirthdate != booking.ContactBirthdate &&
            Accounts.ContactRules.BirthdateError(edits.ContactBirthdate, clock ?? TimeProvider.System, adultRequired: true) is string birthdateError)
        { throw new ReservationValidationException(birthdateError, nameof(edits.ContactBirthdate)); }
        if (address?.Length > 250 || notes.Length > 1000 || edits.Attendees is < 1 or > 640 ||
            (edits.NonPlayerGuests is int visitors && (visitors < 0 || visitors > edits.Attendees)))
        { throw new ReservationValidationException("Check the guest count, address and notes.", nameof(edits.Attendees)); }
        if ((!sameService || edits.Attendees != booking.Attendees) && BookingRules.IsIndividualCoaching(edits.Service) && edits.Attendees != 1)
        { throw new ReservationValidationException("Individual coaching is limited to one guest.", nameof(edits.Attendees)); }
        var nonPlayers = edits.NonPlayerGuests;
        if (edits.Service is "Regular" or "VIP" && (!sameService || edits.Attendees != booking.Attendees || booking.NonPlayerGuests.HasValue))
        { nonPlayers ??= 0; }
        var requested = command.ResourceIds ?? [];
        if (requested.Length > 8 || requested.Distinct().Count() != requested.Length || requested.Any(string.IsNullOrWhiteSpace))
        { throw new ReservationValidationException("Choose available bays for this experience.", nameof(edits.ResourceIds)); }
        var automatic = BookingRules.AssignsSingleBay(edits.Service, offering?.CustomerSelectsBays);
        var keepsBays = sameService && sameTime && (requested.ToHashSet().SetEquals(booking.ResourceIds) || automatic && requested.Length == 0);
        ResourceDto[] selected;
        if (keepsBays)
        {
            selected = (await GetCatalogAsync(ct)).Where(bay => booking.ResourceIds.Contains(bay.Id)).ToArray();
            requested = booking.ResourceIds;
        }
        else
        {
            var available = (await GetScheduleChangeAvailabilityAsync(booking, command.Date, command.StartTime, command.DurationMinutes,
                ct, edits.Service, edits.ServiceEntryId)).Where(bay => bay.Available).Select(bay => bay.Resource);
            selected = automatic ? available.Where(bay => FitsSingleBay(bay, edits.Attendees, nonPlayers))
                .OrderBy(bay => bay.MaxTotalGuests).ThenBy(bay => bay.Id, StringComparer.Ordinal).Take(1).ToArray()
                : available.Where(bay => requested.Contains(bay.Id)).ToArray();
            if (selected.Length == 0 || (!automatic && selected.Length != requested.Length))
            { throw new ReservationValidationException("Choose available bays for this experience.", nameof(edits.ResourceIds)); }
            requested = selected.Select(bay => bay.Id).ToArray();
        }
        if (!keepsBays || edits.Attendees != booking.Attendees || nonPlayers != booking.NonPlayerGuests)
        {
            if (selected.Length != requested.Length) { throw new ReservationValidationException("Choose active bays for this experience.", nameof(edits.ResourceIds)); }
            BookingRules.ValidateGuests(edits.Service, selected, edits.Attendees);
            if (nonPlayers.HasValue) { DistributeGuests(selected, edits.Attendees, nonPlayers.Value); }
        }
        if (keepsBays && firstName == booking.FirstName && lastName == booking.LastName && phone == booking.Phone
            && email == (booking.ContactEmail ?? "") && edits.ContactBirthdate == booking.ContactBirthdate
            && (address ?? "") == (booking.ContactAddress ?? "") && edits.Attendees == booking.Attendees
            && nonPlayers == booking.NonPlayerGuests && notes == booking.Notes)
        { throw new ReservationValidationException("Edit at least one reservation detail before submitting."); }
        var quote = await GetReservationChangeQuoteAsync(booking, command.Date, command.StartTime, command.DurationMinutes,
            edits.Service, edits.ServiceEntryId, requested.Length, ct, requested);
        if (!keepsBays) { CheckDepositChange(booking, quote); }
        if (!keepsBays || edits.QuoteKey is not null)
        {
            var key = QuoteKey(quote, edits.Service, edits.ServiceEntryId, command.Date, command.StartTime, command.DurationMinutes, requested.Length);
            if (edits.QuoteKey != key) { throw new ReservationValidationException("Review the updated price before submitting."); }
        }
        var proposal = new ScheduleChangeRecord
        {
            Id = command.CommandId,
            PayloadHash = hash,
            StartUtc = start,
            EndUtc = end,
            ResourceIds = requested,
            ResourceNames = selected.ToDictionary(bay => bay.Id, bay => bay.Name),
            RequestedUtc = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
            Reason = string.IsNullOrWhiteSpace(command.Reason) ? "No reason provided." : command.Reason.Trim(),
            Details = new(edits.Service, sameService ? booking.ServiceEntryId : edits.ServiceEntryId,
                offering?.Title ?? (sameService ? booking.RentalTitle : null), offering?.Revision, firstName, lastName, phone, email,
                edits.ContactBirthdate, address, edits.Attendees, nonPlayers, notes,
                keepsBays ? booking.RentalTotal : quote.Total)
        };
        try
        {
            await persistence.RequestScheduleChangeAsync(command.BookingId, command.ExpectedRevision, proposal, actor,
                current => CanRequestScheduleChange(Map(current), (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime), ct);
        }
        catch (AllocationConflictException error) { throw new ReservationValidationException(error.Message); }
    }

    public async Task<(string Reference, DateTime StartUtc, DateTime EndUtc)> DecideScheduleChangeAsync(string id, string proposal, long revision, bool approve,
        string[] resources, string actor, string? reason, CancellationToken ct, bool confirmCoach = false)
    {
        if (revision < 0 || !Guid.TryParseExact(proposal, "N", out _) || (approve && resources.Length is (< 1 or > 8))
            || string.IsNullOrWhiteSpace(actor) || reason?.Length > 500 || (!approve && string.IsNullOrWhiteSpace(reason)))
        {
            throw new ReservationValidationException("Check the bay selection and enter a reason when declining (up to 500 characters).");
        }
        try
        {
            if (approve && await persistence.ByIdAsync(id, ct) is
                { ScheduleChange: { Status: "Pending" } change } current && change.Id == proposal)
            {
                var booking = Map(current);
                var local = TimeZoneInfo.ConvertTimeFromUtc(change.StartUtc, ReservationRules.Manila);
                var service = change.Details?.Service ?? booking.Service;
                var serviceId = change.Details is null ? booking.ServiceEntryId : change.Details.ServiceEntryId;
                var offering = await ResolveBookingServiceAsync(service, serviceId, ct, existingBooking: true);
                if (offering?.Pricing?.VipBayRate is not null && change.Details is null)
                {
                    var reviewed = change.ResourceIds.Length == 0 ? booking.ResourceIds : change.ResourceIds;
                    if (await CountPricedVipBaysAsync(offering, reviewed, reviewed.Length, ct)
                        != await CountPricedVipBaysAsync(offering, resources, resources.Length, ct))
                    { throw new ReservationValidationException("Choose replacement bays matching the reviewed Regular and VIP mix."); }
                }
                if (policy.Value.ReservationDepositsEnabled && (change.StartUtc != booking.StartUtc || change.EndUtc != booking.EndUtc
                    || !KeepsService(booking, service, serviceId) || resources.Length != booking.ResourceIds.Length))
                {
                    var quote = await GetReservationChangeQuoteAsync(booking, DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local),
                        (int)(change.EndUtc - change.StartUtc).TotalMinutes, service, serviceId, resources.Length, ct, resources);
                    CheckDepositChange(booking, quote);
                }
            }
            return await persistence.DecideScheduleChangeAsync(id, proposal, revision, approve, resources, actor, reason?.Trim() ?? "",
                (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, ct, validateCapacity: ValidateStoredCapacity,
                validateSession: ValidateChangedSession, requireCoach: PhilippineCoachSchedulesEnabled, confirmCoach: confirmCoach);
        }
        catch (AllocationConflictException error) { throw new ReservationValidationException(error.Message); }
    }

    private void CheckDepositChange(ReservationDto booking, BookingPriceQuote quote)
    {
        if (!policy.Value.ReservationDepositsEnabled && booking.DepositDeadlineUtc is null) { return; }
        var saved = booking.DepositDeadlineUtc.HasValue ? booking.DepositAmount ?? 0 : 0;
        if (saved != quote.DepositAmount)
        { throw new ReservationValidationException("This change affects the deposit. Resolve the original booking with staff before making a replacement."); }
    }
}
