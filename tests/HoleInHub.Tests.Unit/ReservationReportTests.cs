using HoleInHub.Business.Reservations;
using HoleInHub.Data.Reservations;
using Xunit;

namespace HoleInHub.Tests.Unit;

public sealed class ReservationReportTests
{
    [Fact]
    public void CsvTrendsDistinguishSubmittedDemandFromReservedTimeAndAccountForReleasedBlocks()
    {
        var monday = new DateOnly(2026, 11, 16);
        var tuesday = monday.AddDays(1);
        var start = DashboardMetrics.Utc(monday);
        DashboardRow Booking(string id, string status, double from, double to, params string[] bays) => new()
        {
            Id = id, Status = status, Service = "Regular", StartUtc = start.AddHours(from), EndUtc = start.AddHours(to),
            ResourceIds = bays
        };
        var lesson = new ClassSessionRecord
        {
            Id = "shared", StartUtc = start.AddHours(34), EndUtc = start.AddHours(35), ResourceIds = ["east"]
        };
        var first = Booking("class1", "Confirmed", 2, 3);
        var second = Booking("class2", "Completed", 2, 3);
        first.Service = second.Service = "KpgaGroup";
        first.PackageDates = second.PackageDates = [lesson];
        var rows = new[]
        {
            Booking("carry-in", "Completed", -2, 1, "west"),
            Booking("double-bay", "Confirmed", 23.5, 24.75, "east", "west", "east"),
            Booking("waiting", "Pending", 23.75, 25, "west"),
            Booking("missed", "No-show", 37, 38, "east"),
            first, second
        };
        var blocks = new[]
        {
            new ScheduleBlock { StartUtc = start.AddHours(11), EndUtc = start.AddHours(13) },
            new ScheduleBlock { ResourceIds = ["east"], StartUtc = start.AddHours(12), EndUtc = start.AddHours(19),
                ReleasedUtc = start.AddHours(14) },
            new ScheduleBlock { ResourceIds = ["west"], StartUtc = start.AddHours(15), EndUtc = start.AddHours(17),
                ReleasedUtc = start.AddHours(14) }
        };
        var bays = new[]
        {
            new ResourceRecord { Id = "east", Name = "East" },
            new ResourceRecord { Id = "west", Name = "West", Active = false },
            new ResourceRecord { Id = "idle", Name = "Idle" }
        };

        var trends = ReportTrends.Calculate(monday, tuesday, rows, bays, blocks);

        Assert.Equal((3, 2, 2d), (trends.Days[0].Counts.Total, trends.Days[0].Counts.Booked, trends.Days[0].ReservedHours));
        Assert.Equal((3, 2, 2.5d), (trends.Days[1].Counts.Total, trends.Days[1].Counts.Booked, trends.Days[1].ReservedHours));
        Assert.Equal(4.5, trends.Peaks.Sum(row => row.ReservedHours));
        Assert.Equal(6, trends.Peaks.Sum(row => row.Reservations));
        Assert.Equal(5, trends.Demand.Sum(row => row.Counts.Total));
        var lateDemand = Assert.Single(trends.Demand, row => row.Date == monday);
        Assert.Equal((23, 2, 1, 1), (lateDemand.Hour, lateDemand.Counts.Total, lateDemand.Counts.Booked,
            lateDemand.Counts.Statuses["Pending"]));
        var service = Assert.Single(trends.Services, row => row.Service == "KPGA lessons");
        Assert.Equal((monday, tuesday, 2, 1d), (service.From, service.To, service.Counts.Total, service.ReservedHours));
        var eastMonday = Assert.Single(trends.Bays, row => row.Date == monday && row.BayId == "east");
        Assert.Equal((0.5, 10, 0.5), (eastMonday.ReservedHours, eastMonday.AvailableHours, eastMonday.ReservedAvailableHours));
        var eastTuesday = Assert.Single(trends.Bays, row => row.Date == tuesday && row.BayId == "east");
        Assert.Equal((1.75, 14, 1), (eastTuesday.ReservedHours, eastTuesday.AvailableHours, eastTuesday.ReservedAvailableHours));
        var westMonday = Assert.Single(trends.Bays, row => row.Date == monday && row.BayId == "west");
        Assert.Equal(1.5, westMonday.ReservedHours);
        Assert.Null(westMonday.AvailableHours);
        Assert.Contains(trends.Bays, row => row.BayId == "idle" && row.Date == monday && row.AvailableHours == 11 && row.ReservedHours == 0);
    }

    [Fact]
    public void OnlyCompletedVisitsCountAndProfilesAreCountedOnce()
    {
        var day = new DateOnly(2026, 11, 20);
        var start = DashboardMetrics.Utc(day).AddHours(10);
        DashboardRow Row(string id, string status, int offset) => new()
        {
            Id = id,
            Reference = id,
            Service = "Regular",
            Status = status,
            StartUtc = start.AddHours(offset),
            EndUtc = start.AddHours(offset + 1)
        };
        var rows = new[] { Row("first", "Completed", 0), Row("second", "Awaiting settlement", 1),
            Row("return", "Completed", 2), Row("cancelled", "Cancelled", 3), Row("pending", "Pending", 4) };
        var report = ReservationService.CalculateReport(day, day, rows, new Dictionary<string, string>(),
            new Dictionary<string, string>
            {
                ["first"] = "new",
                ["second"] = "new",
                ["return"] = "known",
                ["cancelled"] = "cancelled-only",
                ["pending"] = "pending-only"
            }, new HashSet<string> { "known" });
        Assert.Equal((1, 1), (report.NewCustomers, report.ReturningCustomers));
        Assert.Collection(report.Customers,
            row => Assert.Equal(("first", 2, false), (row.FirstReservation, row.Visits, row.Returning)),
            row => Assert.Equal(("return", 1, true), (row.FirstReservation, row.Visits, row.Returning)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void VolumeAndBayHoursUseClippedManilaIntervalsAndCustomerCountsUseDistinctProfiles(int extraDays)
    {
        var day = new DateOnly(2026, 11, 20);
        var start = DashboardMetrics.Utc(day);
        var end = DashboardMetrics.Utc(day.AddDays(extraDays + 1));
        DashboardRow Row(string id, DateTime begins, DateTime ends, string status) => new()
        {
            Id = id,
            StartUtc = begins,
            EndUtc = ends,
            Service = "WholeShop",
            Status = status,
            ResourceIds = ["r1", "r2", "r1"],
            ResourceNames = new() { ["r1"] = "East" }
        };
        var rows = new[] { Row("1", start.AddHours(-1), start.AddMinutes(90), "Confirmed"),
            Row("2", start, start.AddHours(12), "Pending"), Row("3", end.AddMinutes(-30), end.AddHours(1), "Completed"),
            Row("4", start.AddHours(2), start.AddHours(3), "Cancelled") };
        var report = ReservationService.CalculateReport(day, day.AddDays(extraDays), rows,
            new Dictionary<string, string> { ["WholeShop"] = "Whole shop" },
            new Dictionary<string, string> { ["1"] = "a", ["3"] = "c", ["4"] = "b" }, new HashSet<string> { "c" });
        Assert.Equal(4, report.Volume.Values.Sum());
        Assert.Equal(extraDays == 0 ? 2 : 3, report.Volume[extraDays == 0 ? "00:00" : "2026-11-20"]);
        Assert.Equal(0, report.Volume[extraDays == 0 ? "05:00" : "2026-11-21"]);
        Assert.Equal(4, report.ServiceCounts["Whole shop"]);
        Assert.Equal(4, report.BayHours.Values.Sum());
        Assert.Equal(2, report.BayHours["00:00"]);
        Assert.Equal(1, report.BayHours["01:00"]);
        Assert.Equal(1, report.BayHours["23:00"]);
        Assert.Equal((0, 1, 1), (report.NewCustomers, report.ReturningCustomers, report.UnmatchedReservations));
        Assert.Equal(new[] { "East", "r2", "East" }, report.Rows[0].Bays);
    }
}
