using System.Globalization;
using HoleInHub.Data.Reservations;
using HoleInHub.Data.Services;

namespace HoleInHub.Business.Reservations;

public sealed record CoachRolloutOffering(string Id, string Title, string Status, bool CoverageConfigured);
public sealed record CoachRolloutSession(string Id, string Reference, string Offering, DateTime StartUtc, DateTime EndUtc,
    bool IsClass, string Issue);
public sealed record CoachRolloutReport(bool IndividualSchedulingEnabled, bool ClassEnrollmentEnabled,
    IReadOnlyList<CoachRolloutOffering> Offerings, IReadOnlyList<CoachRolloutSession> Commitments,
    IReadOnlyList<CoachRolloutSession> OverdueRequests);

public sealed partial class ReservationService
{
    public async Task<CoachRolloutReport> GetCoachRolloutAsync(CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var offerings = serviceCatalog?.GetAllAsync(ct) ?? Task.FromResult<IReadOnlyList<ServiceCatalogRecord>>([]);
        var coaches = persistence.ReadCoachesAsync(ct);
        var commitments = persistence.ReadCoachRolloutCommitmentsAsync(now, ct);
        await Task.WhenAll(offerings, coaches, commitments);
        var directory = (await coaches).ToDictionary(x => x.Id);
        var catalog = (await offerings).ToDictionary(x => x.Id);
        var sessions = await commitments;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, ReservationRules.Manila));

        var setup = catalog.Values.Where(x => x.Active && x.BookingService is ("PhilippineCoach" or "KpgaPro" or "KpgaGroup"))
            .Select(x =>
            {
                var eligible = x.CoachIds?.Select(id => directory.GetValueOrDefault(id)).OfType<CoachRecord>().Where(c => c.Active).ToArray() ?? [];
                var covered = eligible.Length > 0 && HasCoachWindow(x, eligible, today, now);
                var status = x.CoachIds is not { Length: > 0 } ? "Select eligible coaches"
                    : eligible.Length == 0 ? "No active eligible coach"
                    : covered ? "Coach coverage configured"
                    : "No eligible coach window in the next 30 Manila dates";
                return new CoachRolloutOffering(x.Id, x.Title, status, covered);
            }).ToArray();

        var overlapping = new HashSet<CoachRolloutCommitment>();
        foreach (var group in sessions.Where(x => !x.Overdue && x.CoachId != null).GroupBy(x => x.CoachId))
        {
            CoachRolloutCommitment? latest = null;
            foreach (var item in group.OrderBy(x => x.StartUtc))
            {
                if (latest is not null && latest.EndUtc > item.StartUtc)
                {
                    overlapping.Add(latest);
                    overlapping.Add(item);
                }
                if (latest is null || item.EndUtc > latest.EndUtc) { latest = item; }
            }
        }

        var issues = new List<CoachRolloutSession>();
        var overdue = new List<CoachRolloutSession>();
        foreach (var session in sessions.Where(x => x.StartUtc > now).OrderBy(x => x.StartUtc).ThenBy(x => x.Reference))
        {
            var offering = catalog.GetValueOrDefault(session.OfferingId);
            var coach = session.CoachId is null ? null : directory.GetValueOrDefault(session.CoachId);
            var issue = session.Overdue ? "Review deadline passed. Use booking review to decide the request."
                : session.CoachId is null ? "No coach assigned"
                : coach is null || !coach.Active ? "Assigned coach is missing or inactive"
                : offering?.CoachIds is { } ids && !ids.Contains(coach.Id) ? "Coach is outside the offering’s eligible roster"
                : !coach.Covers(session.StartUtc, session.EndUtc) ? "Coach schedule does not cover the full session"
                : overlapping.Contains(session) ? "Coach overlaps another booking or class"
                : null;
            if (issue is null) { continue; }
            var row = new CoachRolloutSession(session.Id, session.Reference, offering?.Title ?? session.OfferingId,
                session.StartUtc, session.EndUtc, session.IsClass, issue);
            (session.Overdue ? overdue : issues).Add(row);
        }
        return new(PhilippineCoachSchedulesEnabled, SharedClassesEnabled, setup, issues, overdue);
    }

    private static bool HasCoachWindow(ServiceCatalogRecord offering, CoachRecord[] coaches, DateOnly today, DateTime now)
    {
        // Classes publish explicit dates and times. Individual offerings use the service calendar.
        var rules = offering.BookingService == "KpgaGroup" ? [] : offering.AvailabilityRules ?? ServiceAvailabilityRules.Defaults(offering.BookingService);
        for (var date = today; date < today.AddDays(30); date = date.AddDays(1))
        {
            var key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var exceptions = rules.Where(x => x.Date == key).ToArray();
            var fixedSessions = (exceptions.Length > 0 ? exceptions : rules.Where(x => x.Weekday == (int)date.DayOfWeek))
                .Where(x => x.FixedSession && !x.Closed).ToDictionary(x => x.StartMinute, x => x.EndMinute - x.StartMinute);
            for (var minute = ReservationRules.OpeningHour(date.DayOfWeek) * 60; minute < 1440; minute += 30)
            {
                var duration = fixedSessions.GetValueOrDefault(minute, 30);
                var time = new TimeOnly(minute / 60, minute % 60);
                if (duration is < 30 or > 840 || !ServiceAvailabilityRules.Allows(rules, date, time, duration)) { continue; }
                var (start, end) = ReservationRules.Interval(date, time, duration);
                if (start > now && coaches.Any(coach => coach.Covers(start, end))) { return true; }
            }
        }
        return false;
    }
}
