namespace HoleInHub.Business.Reservations;

public sealed record StaffScheduleBay(string Name, bool Active, IReadOnlyList<StaffScheduleEntry> Entries, string Service = "Regular", string Id = "");
public sealed record StaffScheduleEntry(DateTime Start, DateTime End, string Status,
    string? ReservationId = null, string? Reference = null, string? Service = null, string? Guest = null, int Attendees = 0, string? Reason = null, string? BlockId = null, DateTime? CheckedOut = null,
    long Revision = 0, bool CanMove = false, string Location = "", int BayCount = 1, string? MoveRestriction = null)
{
    public bool HoldsCapacity => Status is "Pending" or "Confirmed" or "Checked-In" or "Blocked";
    public string[]? AllowedBayIds { get; init; }
    public bool CombinedBayPricing { get; init; }
    public string? ClassSessionId { get; init; }
    public bool ScheduleChangePending { get; init; }
}

public sealed partial class ReservationService
{
    public static IReadOnlyList<string> ScheduleListStatuses { get; } =
        ["Pending", "Confirmed", "Checked-In", AttendanceRules.AwaitingSettlement, "Completed", "Cancelled", "Rejected", "Expired", "No-show"];

    public async Task<(IReadOnlyList<DashboardBooking> Bookings, long Total)> GetScheduleListAsync(DateOnly from, DateOnly to, int page, CancellationToken ct, string? status = null)
    {
        if (from > to || from.Year < 2000 || to.Year > 2100)
        {
            throw new ReservationValidationException("Choose a start date on or before the end date, between 2000 and 2100.");
        }
        if (page < 1 || page - 1 > int.MaxValue / 20) { throw new ReservationValidationException("Choose a valid page."); }
        if (status is not null && !ScheduleListStatuses.Contains(status))
        { throw new ReservationValidationException("Choose a listed reservation status."); }
        var (rows, total) = await persistence.ReadScheduleListAsync(DashboardMetrics.Utc(from), DashboardMetrics.Utc(to.AddDays(1)), page, ct, status);
        return (rows.Select(ToScheduleBooking).ToArray(), total);
    }

    public Task<string?> FindStaffBookingAsync(string reference, CancellationToken ct) =>
        persistence.FindIdByReferenceAsync(reference, ct);

    public async Task<IReadOnlyList<StaffScheduleEntry>> SearchStaffBookingsAsync(string term, CancellationToken ct) =>
        (await persistence.SearchStaffBookingsAsync(term, ct)).Select(ScheduleEntry).ToArray();

    public async Task<IReadOnlyList<StaffScheduleBay>> GetStaffScheduleAsync(DateOnly day, CancellationToken ct)
    {
        var start = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), ReservationRules.Manila);
        var end = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), ReservationRules.Manila);
        var (resources, bookings, blocks) = await persistence.ReadScheduleAsync(start, end, ct, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        var classes = await persistence.ClassesAsync(start, end, ct);
        var offerings = serviceCatalog is null || (bookings.Count == 0 && classes.Count == 0)
            ? [] : (await serviceCatalog.GetAllAsync(ct)).ToArray();
        var juniorPrograms = offerings.Where(item => item.BookingService == "KpgaGroup" && item.JuniorOnly)
            .ToDictionary(item => item.Id, item => item.Title);
        var juniorClasses = classes.Where(item => juniorPrograms.ContainsKey(item.ServiceEntryId)).ToArray();
        var juniorClassIds = juniorClasses.Select(item => item.ClassSessionId).ToHashSet();
        var bookingBays = bookings.SelectMany(booking => booking.ResourceIds.Select(id =>
            (Id: id, Name: booking.ResourceNames.GetValueOrDefault(id, id))));
        var bays = resources.Select(resource => (resource.Id, resource.Name, resource.Active, resource.Service))
            .Concat(bookingBays.Select(bay => (bay.Id, bay.Name, Active: false, Service: "Regular")))
            .DistinctBy(bay => bay.Id);

        return bays.Select(bay =>
        {
            var entries = bookings.Where(booking => booking.ResourceIds.Contains(bay.Id)
                    && (booking.ClassSessionId is null || !juniorClassIds.Contains(booking.ClassSessionId)))
                .Select(booking =>
                {
                    var offering = offerings.FirstOrDefault(item => item.Id == (booking.ServiceEntryId ?? booking.Service)
                        && item.BookingService == booking.Service);
                    return ScheduleEntry(booking) with
                    {
                        AllowedBayIds = offering?.AllowedBayIds,
                        CombinedBayPricing = offering?.Pricing?.VipBayRate is not null
                    };
                })
                .Concat(juniorClasses.Where(item => item.ResourceIds.Contains(bay.Id))
                    .Select(item => new StaffScheduleEntry(Local(item.StartUtc), Local(item.EndUtc), "Confirmed",
                        Service: "KpgaGroup", Guest: juniorPrograms[item.ServiceEntryId], Attendees: item.HeldSeats)
                    { ClassSessionId = item.ClassSessionId }))
                .Concat(blocks.Where(block => block.ResourceIds.Contains(bay.Id) || (bay.Active && block.ResourceIds.Length == 0))
                    .Select(block => new StaffScheduleEntry(Local(block.StartUtc), Local(block.EndUtc), "Blocked", Reason: block.Reason, BlockId: block.Id)))
                .OrderBy(entry => entry.Start).ThenBy(entry => entry.End).ToArray();
            return new StaffScheduleBay(bay.Name, bay.Active, entries, bay.Service, bay.Id);
        }).Where(bay => bay.Active || bay.Entries.Count > 0).ToArray();
    }

    private static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, ReservationRules.Manila);

    private StaffScheduleEntry ScheduleEntry(HoleInHub.Data.Reservations.ReservationRecord booking)
    {
        var restriction = StaffMoveRestriction(Map(booking), (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        return new(Local(booking.StartUtc), Local(booking.EndUtc), booking.Status, booking.Id, booking.Reference,
            booking.Service, $"{booking.FirstName} {booking.LastName}".Trim(), booking.Attendees,
            CheckedOut: booking.CheckedOutUtc.HasValue ? Local(booking.CheckedOutUtc.Value) : null,
            Revision: booking.Revision, CanMove: restriction is null,
            Location: string.Join(", ", booking.ResourceIds.Select(id => booking.ResourceNames.GetValueOrDefault(id, id))),
            BayCount: booking.ResourceIds.Length, MoveRestriction: restriction)
        { ScheduleChangePending = booking.ScheduleChange?.Status == "Pending" };
    }
}
