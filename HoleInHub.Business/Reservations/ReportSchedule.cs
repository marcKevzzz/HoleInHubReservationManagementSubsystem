using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

internal static class ReportSchedule
{
    internal static DateTime FirstStart(DashboardRow row, DateTime start, DateTime end) =>
        row.PackageDates?.Where(date => date.StartUtc < end && date.EndUtc > start)
            .Select(date => date.StartUtc).DefaultIfEmpty(row.StartUtc).Min() ?? row.StartUtc;

    internal static IEnumerable<(string Service, DateTime StartUtc, DateTime EndUtc, string[] ResourceIds)> Reserved(
        IEnumerable<DashboardRow> rows, DateTime start, DateTime end)
    {
        var countedClasses = new HashSet<string>();
        foreach (var row in rows.Where(row => DashboardMetrics.BookedStatuses.Contains(row.Status)))
        {
            if (row.PackageDates is { } lessons)
            {
                foreach (var lesson in lessons.Where(date => date.StartUtc < end && date.EndUtc > start
                    && countedClasses.Add(date.ClassSessionId)))
                {
                    yield return (row.Service, Later(start, lesson.StartUtc), Earlier(end, lesson.EndUtc),
                        lesson.ResourceIds.Distinct().ToArray());
                }
            }
            else if (row.StartUtc < end && row.EndUtc > start && (row.ClassSessionId == null || countedClasses.Add(row.ClassSessionId)))
            {
                yield return (row.Service, Later(start, row.StartUtc), Earlier(end, row.EndUtc), row.ResourceIds.Distinct().ToArray());
            }
        }
    }

    internal static IEnumerable<(DateTime StartUtc, DateTime EndUtc)> SplitHours(DateTime start, DateTime end)
    {
        for (var cursor = start; cursor < end;)
        {
            var next = Earlier(end, cursor.Date.AddHours(cursor.Hour + 1));
            yield return (cursor, next);
            cursor = next;
        }
    }

    internal static DateTime Earlier(DateTime left, DateTime right) => left < right ? left : right;
    internal static DateTime Later(DateTime left, DateTime right) => left > right ? left : right;
}
