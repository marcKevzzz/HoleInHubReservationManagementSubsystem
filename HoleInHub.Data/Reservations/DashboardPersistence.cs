using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed class DashboardRow
{
    public string Id { get; set; } = "";
    public string Reference { get; set; } = "";
    public int? LearnerSeats { get; set; }
    public string? ClassSessionId { get; set; }
    public ClassSessionRecord[]? PackageDates { get; set; }
    public PackageSeat[]? PackageSeats { get; set; }
    public string Guest { get; set; } = "";
    public string Service { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string[] ResourceIds { get; set; } = [];
    public Dictionary<string, string> ResourceNames { get; set; } = [];
    public bool CancellationRequested { get; set; }
    public DateTime? CheckedInUtc { get; set; }
}

public sealed partial class ReservationPersistence
{
    private static readonly System.Linq.Expressions.Expression<Func<ReservationRecord, DashboardRow>> DashboardProjection = x => new DashboardRow
    {
        Id = x.Id,
        Reference = x.Reference,
        ClassSessionId = x.ClassSessionId,
        LearnerSeats = x.ClassSessionId == null ? null : (int?)x.Learners!.Count(l => l.State == "Enrolled"),
        PackageDates = x.PackageDates,
        PackageSeats = x.PackageSeats,
        Guest = (x.FirstName ?? "") + " " + (x.LastName ?? ""),
        Service = x.Service,
        Status = x.Status,
        StartUtc = x.StartUtc,
        EndUtc = x.EndUtc,
        ResourceIds = x.ResourceIds,
        ResourceNames = x.ResourceNames,
        CancellationRequested = x.CancellationRequested,
        CheckedInUtc = x.CheckedInUtc
    };

    private static FilterDefinition<ReservationRecord> Overlaps(DateTime start, DateTime end) =>
        Builders<ReservationRecord>.Filter.Where(x => (x.StartUtc < end && x.EndUtc > start) || (x.PackageDates != null && x.PackageDates.Any(d => d.StartUtc < end && d.EndUtc > start)));

    // Explicit bound: callers reject an oversized range rather than reporting truncated totals.
    public Task<List<DashboardRow>> ReadDashboardRowsAsync(DateTime start, DateTime end, CancellationToken ct) =>
        Reservations.Find(Overlaps(start, end)).Project(DashboardProjection).Limit(20001).ToListAsync(ct);

    public async Task<(List<DashboardRow> Rows, long Total)> ReadScheduleListAsync(DateTime start, DateTime end, int page, CancellationToken ct, string? status = null)
    {
        var filter = Overlaps(start, end);
        if (status is not null) { filter &= Builders<ReservationRecord>.Filter.Eq(row => row.Status, status); }
        var count = Reservations.CountDocumentsAsync(filter, cancellationToken: ct);
        var rows = ReadBookingPageAsync(filter, page, 20, ct);
        await Task.WhenAll(count, rows);
        return (await rows, await count);
    }

    public async Task<(Dictionary<string, int> Counts, int RangeTotal)> ReadReportStatusCountsAsync(
        DateTime start, DateTime end, string? service, CancellationToken ct)
    {
        var groups = await Reservations.Aggregate().Match(Overlaps(start, end))
            .Group(row => new { row.Service, row.Status }, group => new { group.Key, Count = group.Count() }).ToListAsync(ct);
        return (groups.Where(group => string.IsNullOrEmpty(service) || group.Key.Service == service)
            .GroupBy(group => group.Key.Status).ToDictionary(group => group.Key, group => group.Sum(item => item.Count)),
            groups.Sum(group => group.Count));
    }

    public Task<List<DashboardRow>> ReadDashboardSliceAsync(DateTime start, DateTime end, string? service,
        string[]? statuses, bool excludeStatuses, (DateTime Start, DateTime End)[] intervals, bool byStart,
        int page, CancellationToken ct)
    {
        var f = Builders<ReservationRecord>.Filter;
        var filter = Overlaps(start, end);
        if (service is not null)
        {
            filter &= f.Eq(x => x.Service, service);
        }

        if (statuses is not null)
        {
            filter &= excludeStatuses ? f.Nin(x => x.Status, statuses) : f.In(x => x.Status, statuses);
        }

        if (intervals.Length > 0)
        {
            filter &= f.Or(intervals.Select(interval => byStart
                ? f.Gte(x => x.StartUtc, interval.Start) & f.Lt(x => x.StartUtc, interval.End)
                : f.Lt(x => x.StartUtc, interval.End) & f.Gt(x => x.EndUtc, interval.Start)));
        }

        return ReadBookingPageAsync(filter, page, 21, ct);
    }

    private Task<List<DashboardRow>> ReadBookingPageAsync(FilterDefinition<ReservationRecord> filter, int page, int limit, CancellationToken ct) =>
        Reservations.Find(filter).SortBy(x => x.StartUtc).ThenBy(x => x.Id)
            .Skip(checked((page - 1) * 20)).Limit(limit).Project(DashboardProjection).ToListAsync(ct);

    public async Task<(List<ResourceRecord> Resources, List<DashboardRow> Bookings, List<ScheduleBlock> Blocks)> ReadDashboardLiveAsync(DateTime now, CancellationToken ct)
    {
        var resources = Resources.Find(x => x.Active).SortBy(x => x.Id).ToListAsync(ct);
        var filter = Builders<ReservationRecord>.Filter;
        var scheduled = HoldingCapacity(now) & filter.Where(x => x.StartUtc <= now && x.EndUtc > now);
        var bookings = Reservations.Find(filter.Eq(x => x.Status, "Checked-In") | scheduled)
            .Project(DashboardProjection).ToListAsync(ct);
        var blocks = context.Database.GetCollection<ScheduleBlock>("schedule_blocks")
            .Find(x => x.ReleasedUtc == null && x.StartUtc <= now && x.EndUtc > now).ToListAsync(ct);
        await Task.WhenAll(resources, bookings, blocks);
        return (await resources, await bookings, await blocks);
    }
}
