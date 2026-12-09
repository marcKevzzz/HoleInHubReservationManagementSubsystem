using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public sealed record ReportTrendCounts(int Total, IReadOnlyDictionary<string, int> Statuses)
{
    public int Booked => DashboardMetrics.BookedStatuses.Sum(status => Statuses.GetValueOrDefault(status));

    internal static ReportTrendCounts From(IEnumerable<string> statuses)
    {
        var counts = statuses.CountBy(status => status).ToDictionary();
        return new(counts.Values.Sum(), counts);
    }
}

public sealed record ReportDayTrend(DateOnly Date, ReportTrendCounts Counts, double ReservedHours);
public sealed record ReportPeakTrend(DayOfWeek Weekday, int Hour, int DatesInRange, int Reservations, double ReservedHours);
public sealed record ReportServiceTrend(DateOnly From, DateOnly To, string Service, ReportTrendCounts Counts, double ReservedHours);
public sealed record ReportDemandTrend(DateOnly Date, int Hour, string Service, ReportTrendCounts Counts);
public sealed record ReportBayTrend(DateOnly Date, string BayId, string Name, string? Type, double ReservedHours,
    double? AvailableHours, double? ReservedAvailableHours);

public sealed record ReportTrends(IReadOnlyList<ReportDayTrend> Days, IReadOnlyList<ReportPeakTrend> Peaks,
    IReadOnlyList<ReportServiceTrend> Services, IReadOnlyList<ReportDemandTrend> Demand, IReadOnlyList<ReportBayTrend> Bays)
{
    public static ReportTrends Calculate(DateOnly from, DateOnly to, IReadOnlyList<DashboardRow> rows,
        IReadOnlyList<ResourceRecord> directory, IReadOnlyList<ScheduleBlock> blocks)
    {
        var start = DashboardMetrics.Utc(from);
        var end = DashboardMetrics.Utc(to.AddDays(1));
        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToArray();
        DateOnly WeekStart(DateOnly day)
        {
            var monday = day.AddDays(-((int)day.DayOfWeek + 6) % 7);
            return monday < from ? from : monday;
        }

        var bookings = rows.Select(row =>
        {
            var first = ReportSchedule.FirstStart(row, start, end);
            var local = DashboardMetrics.Local(ReportSchedule.Later(first, start));
            return (Date: DateOnly.FromDateTime(local), local.Hour, row.Service, row.Status, StartsInRange: first >= start && first < end);
        }).ToArray();
        var allocations = ReportSchedule.Reserved(rows, start, end).ToArray();
        var hours = allocations.SelectMany(allocation => ReportSchedule.SplitHours(allocation.StartUtc, allocation.EndUtc).Select(hour =>
        {
            var local = DashboardMetrics.Local(hour.StartUtc);
            return (Date: DateOnly.FromDateTime(local), local.Hour, allocation.Service,
                Hours: (hour.EndUtc - hour.StartUtc).TotalHours * allocation.ResourceIds.Length);
        })).ToArray();

        var dailyBookings = bookings.ToLookup(row => row.Date, row => row.Status);
        var dailyHours = hours.ToLookup(row => row.Date, row => row.Hours);
        var daily = days.Select(day => new ReportDayTrend(day, ReportTrendCounts.From(dailyBookings[day]), dailyHours[day].Sum())).ToArray();

        var peakBookings = bookings.ToLookup(row => (row.Date.DayOfWeek, row.Hour));
        var peakHours = hours.ToLookup(row => (row.Date.DayOfWeek, row.Hour), row => row.Hours);
        var peaks = days.GroupBy(day => day.DayOfWeek).OrderBy(group => ((int)group.Key + 6) % 7)
            .SelectMany(group => Enumerable.Range(0, 24).Select(hour => new ReportPeakTrend(group.Key, hour,
                group.Count(), peakBookings[(group.Key, hour)].Count(), peakHours[(group.Key, hour)].Sum()))).ToArray();

        var serviceBookings = bookings.ToLookup(row => (Week: WeekStart(row.Date), row.Service), row => row.Status);
        var serviceHours = hours.ToLookup(row => (Week: WeekStart(row.Date), row.Service), row => row.Hours);
        var services = serviceBookings.Select(group => group.Key).Union(serviceHours.Select(group => group.Key))
            .OrderBy(key => key.Week).ThenBy(key => key.Service, StringComparer.Ordinal)
            .Select(key => new ReportServiceTrend(key.Week,
                key.Week.AddDays(Math.Min(to.DayNumber - key.Week.DayNumber, (7 - (int)key.Week.DayOfWeek) % 7)),
                DashboardMetrics.ServiceLabel(key.Service), ReportTrendCounts.From(serviceBookings[key]), serviceHours[key].Sum())).ToArray();

        var demand = bookings.Where(row => row.StartsInRange).GroupBy(row => (row.Date, row.Hour, row.Service), row => row.Status)
            .OrderBy(group => group.Key.Date).ThenBy(group => group.Key.Hour).ThenBy(group => group.Key.Service, StringComparer.Ordinal)
            .Select(group => new ReportDemandTrend(group.Key.Date, group.Key.Hour, DashboardMetrics.ServiceLabel(group.Key.Service),
                ReportTrendCounts.From(group))).ToArray();

        var bayHours = allocations.SelectMany(allocation => allocation.ResourceIds.Select(id => new
        {
            Id = id, Interval = new OccupiedInterval(allocation.StartUtc, allocation.EndUtc)
        })).ToLookup(row => row.Id, row => row.Interval);
        var names = rows.SelectMany(row => row.ResourceNames).DistinctBy(pair => pair.Key).ToDictionary();
        var resources = directory.ToDictionary(bay => bay.Id);
        var bayIds = directory.Where(bay => bay.Active && bay.Service is ("Regular" or "VIP")).Select(bay => bay.Id)
            .Union(bayHours.Select(group => group.Key)).Order(StringComparer.Ordinal);
        var venueBlocks = blocks.Where(block => block.ResourceIds.Length == 0).Select(BlockInterval).ToArray();
        var bayBlocks = blocks.SelectMany(block => block.ResourceIds.Select(id => (Id: id, Interval: BlockInterval(block))))
            .ToLookup(row => row.Id, row => row.Interval);
        var bays = new List<ReportBayTrend>();
        foreach (var id in bayIds)
        {
            var bay = resources.GetValueOrDefault(id);
            var reserved = bayHours[id].ToArray();
            var blocked = venueBlocks.Concat(bayBlocks[id]).ToArray();
            foreach (var day in days)
            {
                var dayStart = DashboardMetrics.Utc(day);
                var dayEnd = dayStart.AddDays(1);
                var open = dayStart.AddHours(ReservationRules.OpeningHour(day.DayOfWeek));
                var reservedHours = reserved.Sum(interval => Math.Max(0,
                    (ReportSchedule.Earlier(interval.EndUtc, dayEnd) - ReportSchedule.Later(interval.StartUtc, dayStart)).TotalHours));
                if (bay is not { Active: true, Service: "Regular" or "VIP" })
                {
                    if (reservedHours > 0)
                    {
                        bays.Add(new(day, id, bay?.Name ?? names.GetValueOrDefault(id, id), bay?.Service, reservedHours, null, null));
                    }
                    continue;
                }
                var blockedHours = CoveredHours(blocked, open, dayEnd);
                double available = (dayEnd - open).TotalHours - blockedHours;
                double reservedAvailable = CoveredHours(reserved.Concat(blocked), open, dayEnd) - blockedHours;
                bays.Add(new(day, id, bay.Name, bay.Service, reservedHours, available, reservedAvailable));
            }
        }
        return new(daily, peaks, services, demand, bays.OrderBy(row => row.Date).ThenBy(row => row.BayId, StringComparer.Ordinal).ToArray());
    }

    private static OccupiedInterval BlockInterval(ScheduleBlock block) =>
        new(block.StartUtc, ReportSchedule.Earlier(block.EndUtc, block.ReleasedUtc ?? block.EndUtc));

    private static double CoveredHours(IEnumerable<OccupiedInterval> intervals, DateTime start, DateTime end)
    {
        long ticks = 0;
        var coveredUntil = start;
        foreach (var interval in intervals.Where(interval => interval.StartUtc < end && interval.EndUtc > start
            && interval.StartUtc < interval.EndUtc).OrderBy(interval => interval.StartUtc))
        {
            var next = ReportSchedule.Earlier(interval.EndUtc, end);
            var begins = ReportSchedule.Later(interval.StartUtc, coveredUntil);
            if (next > begins)
            {
                ticks += (next - begins).Ticks;
                coveredUntil = next;
            }
        }
        return TimeSpan.FromTicks(ticks).TotalHours;
    }
}
