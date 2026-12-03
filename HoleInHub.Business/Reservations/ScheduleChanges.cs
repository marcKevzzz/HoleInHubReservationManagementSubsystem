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
}
public sealed record ScheduleChangeDto(string Id, string Status, DateTime RequestedUtc, DateTime? DecidedUtc,
    DateTime StartUtc, DateTime EndUtc, string Reason, string[] ResourceIds, Dictionary<string, string> ResourceNames);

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

    public async Task<bool> IsJuniorProgramAsync(ReservationDto booking, CancellationToken ct) =>
        booking.Service == "KpgaGroup" && serviceCatalog is not null &&
        (await serviceCatalog.GetBookingServiceAsync(booking.ServiceEntryId ?? booking.Service, ct))?.JuniorOnly == true;

    public static bool CanRequestScheduleChange(ReservationDto booking, DateTime now) =>
        booking.StartUtc >= now.AddHours(1) && (booking.ClassSessionId is null ? CanMoveStaffBooking(booking, now)
            : booking.Status == "Confirmed" && !booking.CancellationRequested && booking.ScheduleChange?.Status != "Pending");

    public static bool CanMoveStaffBooking(ReservationDto booking, DateTime now) => StaffMoveRestriction(booking, now) is null;

    public async Task<IReadOnlyList<ResourceDto>> GetScheduleChangeBaysAsync(ReservationDto booking, CancellationToken ct)
    {
        var offering = await ResolveBookingServiceAsync(booking.Service, booking.ServiceEntryId, ct, existingBooking: true);
        return await GetServiceBaysAsync(booking.Service, offering, ct);
    }

    public async Task<IReadOnlyList<AvailabilityDto>> GetScheduleChangeAvailabilityAsync(
        ReservationDto booking, DateOnly date, TimeOnly time, int duration, CancellationToken ct)
    {
        var offering = await ResolveBookingServiceAsync(booking.Service, booking.ServiceEntryId, ct, existingBooking: true);
        var (start, end) = PreviewServiceInterval(offering, date, time, duration, booking.Service);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        await LoadOperationalPolicyAsync(ct);
        effectivePolicy.ValidateCoverage(now);
        GetReviewDeadline(booking.Service, start, now);
        var occupied = await persistence.OccupiedAsync(start, end, ct, now.UtcDateTime, booking.Id);
        var coachAvailable = true;
        if (RequiresCoach(booking.Service) || booking.CoachId is not null)
        {
            var coaches = await persistence.AvailableCoachesAsync(start, end, now.UtcDateTime, ct,
                booking.Id, booking.ServiceEntryId ?? booking.Service, assigningExisting: false);
            coachAvailable = coaches.Any(coach => booking.CoachId is null || booking.CoachId == coach.Id);
        }
        return (await GetServiceBaysAsync(booking.Service, offering, ct))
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
        if (await IsJuniorProgramAsync(booking, ct))
        { throw new ReservationValidationException("Junior Golf Program registrations follow their published schedule."); }
        var (start, end) = booking.ClassSessionId is not null
            ? ReservationRules.Interval(command.Date, command.StartTime, command.DurationMinutes)
            : await PreviewBookingIntervalAsync(command.Date, command.StartTime, command.DurationMinutes, booking.Service, ct, booking.ServiceEntryId, existingBooking: true);
        Dictionary<string, string> requestedNames = [];
        if (requested is not null)
        {
            var options = booking.ClassSessionId is null ? await GetScheduleChangeBaysAsync(booking, ct) : [];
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
                booking.ClassSessionId is null ? nameof(command.ResourceIds) : nameof(command.StartTime));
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

    public async Task<(string Reference, DateTime StartUtc, DateTime EndUtc)> DecideScheduleChangeAsync(string id, string proposal, long revision, bool approve,
        string[] resources, string actor, string? reason, CancellationToken ct)
    {
        if (revision < 0 || !Guid.TryParseExact(proposal, "N", out _) || (approve && resources.Length is (< 1 or > 8))
            || string.IsNullOrWhiteSpace(actor) || reason?.Length > 500 || (!approve && string.IsNullOrWhiteSpace(reason)))
        {
            throw new ReservationValidationException("Check the bay selection and enter a reason when declining (up to 500 characters).");
        }
        try
        {
            return await persistence.DecideScheduleChangeAsync(id, proposal, revision, approve, resources, actor, reason?.Trim() ?? "",
                (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, ct, validateCapacity: ValidateStoredCapacity, validateSession: ValidateChangedSession, requireCoach: PhilippineCoachSchedulesEnabled);
        }
        catch (AllocationConflictException error) { throw new ReservationValidationException(error.Message); }
    }
}
