using HoleInHub.Data.Customers;
using MongoDB.Driver;
using MongoDB.Driver.Linq;

namespace HoleInHub.Data.Reservations;

public sealed record ReportCancellationRow(string Reference, string Customer, string Service, DateTime StartUtc,
    DateTime CancelledUtc, string Actor, string Reason);

public sealed partial class ReservationPersistence
{
    public sealed record BookingSelection(string Service, string[] Bays);

    public Task<List<BookingSelection>> ReadCompletedSelectionsAsync(DateTime from, DateTime until, CancellationToken ct) =>
        Reservations.Find(r => r.Status == "Completed" && r.StartUtc >= from && r.StartUtc < until)
            .Project(r => new BookingSelection(r.ServiceEntryId ?? r.Service, r.ResourceIds)).ToListAsync(ct);

    public Task<List<ScheduleBlock>> ReadReportBlocksAsync(DateTime start, DateTime end, CancellationToken ct) =>
        Blocks.Find(x => x.StartUtc < end && x.EndUtc > start && (x.ReleasedUtc == null || x.ReleasedUtc > start))
            .Project(x => new ScheduleBlock
            {
                StartUtc = x.StartUtc, EndUtc = x.EndUtc, ReleasedUtc = x.ReleasedUtc, ResourceIds = x.ResourceIds
            }).Limit(20001).ToListAsync(ct);

    public async Task<IReadOnlyList<ReportCancellationRow>> ReadReportCancellationsAsync(
        DateTime start, DateTime end, string? service, CancellationToken ct)
    {
        var rows = await Reservations.Find(row => (service == null || service == "" || row.Service == service)
                && row.History.Any(entry => entry.EventType == "ReservationCancelled" && entry.AtUtc >= start && entry.AtUtc < end))
            .Project(row => new
            {
                row.ReservationId,
                row.FirstName,
                row.LastName,
                row.Service,
                row.StartUtc,
                Events = row.History.Where(entry => entry.EventType == "ReservationCancelled"
                    && entry.AtUtc >= start && entry.AtUtc < end).ToArray()
            }).Limit(20001).ToListAsync(ct);
        return rows.SelectMany(row => row.Events.Select(entry => new ReportCancellationRow(row.ReservationId,
            $"{row.FirstName} {row.LastName}".Trim(), row.Service, row.StartUtc, entry.AtUtc, entry.Actor, entry.Reason)))
            .OrderBy(row => row.CancelledUtc).ThenBy(row => row.Reference, StringComparer.Ordinal).ToArray();
    }

    public async Task<(Dictionary<string, string> Profiles, HashSet<string> Returning)> ReadReportProfilesAsync(
        string[] bookingIds, DateTime periodStart, CancellationToken ct)
    {
        var memberships = context.Database.GetCollection<CustomerMembershipRecord>(CustomerProfilePersistence.MembershipsName);
        var profiles = new Dictionary<string, string>();
        foreach (var ids in bookingIds.Chunk(1000))
        {
            var matches = await memberships.Find(x => Enumerable.Contains(ids, x.Id))
                .Project(x => new { x.Id, x.ProfileId }).ToListAsync(ct);
            foreach (var match in matches) { profiles.Add(match.Id, match.ProfileId); }
        }

        var returning = new HashSet<string>();
        foreach (var ids in profiles.Values.Distinct().Chunk(1000))
        {
            var prior = from member in memberships.AsQueryable()
                        where Enumerable.Contains(ids, member.ProfileId)
                        join booking in Reservations.AsQueryable() on member.Id equals booking.Id
                        where (booking.Status == "Completed" || booking.Status == "Awaiting settlement")
                            && (booking.CheckedOutUtc ?? booking.EndUtc) <= periodStart
                        select member.ProfileId;
            returning.UnionWith(await prior.Distinct().ToListAsync(ct));
        }
        return (profiles, returning);
    }
}
