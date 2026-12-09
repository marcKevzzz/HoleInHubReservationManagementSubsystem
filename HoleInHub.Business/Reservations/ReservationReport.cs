using System.Globalization;
using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public sealed record ReportCustomer(string Customer, string FirstReservation, DateTime FirstSessionUtc, int Visits, bool Returning);
public sealed record ReportCancellation(string Reference, string Customer, string Service, DateTime StartUtc,
    DateTime CancelledUtc, string Actor, string Reason);

public sealed record ReservationReport(IReadOnlyList<DashboardBooking> Rows, IReadOnlyDictionary<string, string> Services,
    IReadOnlyDictionary<string, int> Volume, IReadOnlyDictionary<string, int> ServiceCounts, IReadOnlyDictionary<string, double> BayHours,
    int NewCustomers, int ReturningCustomers, int UnmatchedReservations)
{
    public BookingOutcomes Outcomes { get; init; } = new(default, default, default, default, default);
    public IReadOnlyList<OutcomeWeek> Weeks { get; init; } = [];
    public IReadOnlyList<ReportCustomer> Customers { get; init; } = [];
    public IReadOnlyList<ReportCancellation> Cancellations { get; init; } = [];
    public IReadOnlyList<DashboardBooking> Unmatched { get; init; } = [];
    public ReportTrends? Trends { get; init; }
}

public sealed partial class ReservationService
{
    public async Task<IReadOnlyDictionary<string, int>?> GetReportComparisonAsync(
        DateOnly from, DateOnly to, string? service, CancellationToken ct)
    {
        var (counts, total) = await persistence.ReadReportStatusCountsAsync(
            DashboardMetrics.Utc(from), DashboardMetrics.Utc(to.AddDays(1)), service, ct);
        return total <= 20000 ? counts : null;
    }

    public async Task<(Dictionary<string, int> Counts, DashboardBooking[] Rows, int Page, int Pages)> GetReportListAsync(
        DateOnly from, DateOnly to, string? service, string? status, int page, CancellationToken ct)
    {
        DashboardMetrics.ValidateRange(from, to);
        var start = DashboardMetrics.Utc(from);
        var end = DashboardMetrics.Utc(to.AddDays(1));
        var (counts, total) = await persistence.ReadReportStatusCountsAsync(start, end, service, ct);
        ValidateReportSize(total);
        var matches = string.IsNullOrEmpty(status) ? counts.Values.Sum() : counts.GetValueOrDefault(status);
        var pages = Math.Max(1, (matches + 19) / 20);
        page = Math.Clamp(page, 1, pages);
        var rows = await persistence.ReadDashboardSliceAsync(start, end, string.IsNullOrEmpty(service) ? null : service,
            string.IsNullOrEmpty(status) ? null : [status], false, [], false, page, ct);
        return (counts, rows.Take(20).Select(ToScheduleBooking).ToArray(), page, pages);
    }

    private static void ValidateReportSize(int count)
    {
        if (count > 20000)
        {
            throw new ReservationValidationException("This range contains too many reservations. Choose a shorter date range.");
        }
    }

    public async Task<ReservationReport> GetReportAsync(DateOnly from, DateOnly to, string? service, CancellationToken ct,
        bool includeExportDetails = false, bool includeCsvTrends = false)
    {
        DashboardMetrics.ValidateRange(from, to);
        var start = DashboardMetrics.Utc(from);
        var end = DashboardMetrics.Utc(to.AddDays(1));
        var source = await persistence.ReadDashboardRowsAsync(start, end, ct);
        ValidateReportSize(source.Count);

        var services = source.Select(row => row.Service).Distinct().Order(StringComparer.Ordinal)
            .ToDictionary(id => id, DashboardMetrics.ServiceLabel);
        var rows = source.Where(row => string.IsNullOrEmpty(service) || row.Service == service)
            .OrderBy(row => row.StartUtc).ThenBy(row => row.Id, StringComparer.Ordinal).ToArray();
        var (profiles, returning) = await persistence.ReadReportProfilesAsync(rows.Select(row => row.Id).ToArray(), start, ct);
        var outcomes = await persistence.ReadOutcomeRowsAsync(start, end, service, ct);
        ValidateReportSize(outcomes.Count);
        var cancellations = includeExportDetails ? await persistence.ReadReportCancellationsAsync(start, end, service, ct) : [];
        ValidateReportSize(cancellations.Count);
        ReportTrends? trends = null;
        if (includeCsvTrends)
        {
            var directory = persistence.ReadResourceDirectoryAsync(ct);
            var blocks = persistence.ReadReportBlocksAsync(start, end, ct);
            await Task.WhenAll(directory, blocks);
            ValidateReportSize((await blocks).Count);
            trends = ReportTrends.Calculate(from, to, rows, await directory, await blocks);
        }
        var weeks = new List<OutcomeWeek>();
        for (var day = from; day <= to;)
        {
            var last = day.AddDays(Math.Min(to.DayNumber - day.DayNumber, (7 - (int)day.DayOfWeek) % 7));
            weeks.Add(new(day, last, BookingOutcomes.ForPeriod(outcomes, day, last)));
            day = last.AddDays(1);
        }
        return CalculateReport(from, to, rows, services, profiles, returning) with
        {
            Outcomes = BookingOutcomes.ForPeriod(outcomes, from, to),
            Weeks = weeks,
            Trends = trends,
            Cancellations = cancellations.Select(row => new ReportCancellation(row.Reference, row.Customer,
                DashboardMetrics.ServiceLabel(row.Service), row.StartUtc, row.CancelledUtc, row.Actor, row.Reason)).ToArray()
        };
    }

    public static ReservationReport CalculateReport(DateOnly from, DateOnly to, IReadOnlyList<DashboardRow> rows,
        IReadOnlyDictionary<string, string> services, IReadOnlyDictionary<string, string> profiles, IReadOnlySet<string> returning)
    {
        var start = DashboardMetrics.Utc(from);
        var end = DashboardMetrics.Utc(to.AddDays(1));
        static string Hour(int hour) => hour.ToString("00", CultureInfo.InvariantCulture) + ":00";
        static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var hours = Enumerable.Range(0, 24).ToDictionary(Hour, _ => 0d);
        var volume = from == to ? hours.Keys.ToDictionary(hour => hour, _ => 0)
            : Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).ToDictionary(offset => Day(from.AddDays(offset)), _ => 0);
        foreach (var row in rows)
        {
            var firstStart = ReportSchedule.FirstStart(row, start, end);
            var local = DashboardMetrics.Local(firstStart < start ? start : firstStart);
            volume[from == to ? Hour(local.Hour) : Day(DateOnly.FromDateTime(local))]++;
        }
        foreach (var allocation in ReportSchedule.Reserved(rows, start, end))
        {
            foreach (var hour in ReportSchedule.SplitHours(allocation.StartUtc, allocation.EndUtc))
            {
                hours[Hour(DashboardMetrics.Local(hour.StartUtc).Hour)] +=
                    (hour.EndUtc - hour.StartUtc).TotalHours * allocation.ResourceIds.Length;
            }
        }
        var bookings = rows.Select(ToScheduleBooking).ToArray();
        var customers = bookings.Where(row => row.Status is ("Completed" or AttendanceRules.AwaitingSettlement)
                && profiles.ContainsKey(row.Id))
            .GroupBy(row => profiles[row.Id]).Select(group =>
            {
                var first = group.OrderBy(row => row.StartUtc).ThenBy(row => row.Id, StringComparer.Ordinal).First();
                return new ReportCustomer(first.Guest, first.Reference, first.StartUtc, group.Count(), returning.Contains(group.Key));
            }).OrderBy(row => row.FirstSessionUtc).ThenBy(row => row.FirstReservation, StringComparer.Ordinal).ToArray();
        var repeat = customers.Count(row => row.Returning);
        var unmatched = bookings.Where(row => !profiles.ContainsKey(row.Id)).ToArray();
        return new(bookings, services, volume, bookings.GroupBy(row => row.Service).ToDictionary(group => group.Key, group => group.Count()),
            hours, customers.Length - repeat, repeat, unmatched.Length)
        { Customers = customers, Unmatched = unmatched };
    }

    private static DashboardBooking ToScheduleBooking(DashboardRow row) => ToDashboardBooking(row) with
    {
        Bays = row.ResourceIds.Select(id => row.ResourceNames.GetValueOrDefault(id, id)).ToArray()
    };
}
