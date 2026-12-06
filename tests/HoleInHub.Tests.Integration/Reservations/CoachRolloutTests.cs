using HoleInHub.Business.Reservations;
using HoleInHub.Data.Reservations;
using HoleInHub.Data.Services;
using HoleInHub.Tests.Integration.Fixtures;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Integration.Reservations;

[Trait("Category", "Integration")]
public sealed class CoachRolloutTests(MongoDbFixture fixture) : IClassFixture<MongoDbFixture>
{
    [Fact]
    public async Task ReadOnlyRolloutReportsCoverageAndCommitmentIssuesWithSchedulingOff()
    {
        Assert.True(fixture.IsServerAvailable, "Start the local MongoDB replica set.");
        var db = fixture.CreateDbContext();
        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        var start = now.AddDays(1).AddHours(5);
        var catalog = db.Database.GetCollection<ServiceCatalogRecord>("service_catalog");
        await catalog.InsertManyAsync([
            new() { Id = "private", Title = "Private lesson", BookingService = "PhilippineCoach", Active = true, CoachIds = ["coach"] },
            new() { Id = "junior", Title = "Junior program", BookingService = "KpgaGroup", JuniorOnly = true, Active = true, CoachIds = ["coach"] },
            new() { Id = "unconfigured", BookingService = "PhilippineCoach", Active = true },
            new() { Id = "inactive-roster", BookingService = "PhilippineCoach", Active = true, CoachIds = ["inactive"] },
            new() { Id = "no-window", BookingService = "KpgaPro", Active = true, CoachIds = ["coach"],
                AvailabilityRules = [new(2, null, 780, 1020, true, false)] }
        ]);
        await db.Database.GetCollection<CoachRecord>("coaches").InsertManyAsync([
            new() { Id = "coach", Active = true, WeeklyHours = [new(DayOfWeek.Tuesday, 780, 960)] },
            new() { Id = "inactive", Active = false }
        ]);
        var reservations = db.Database.GetCollection<ReservationRecord>("reservations");
        await reservations.InsertManyAsync([
            new() { Id = "private-overlap", Reference = "HIH-PRIVATE", Service = "PhilippineCoach", ServiceEntryId = "private",
                Status = "Confirmed", CoachId = "coach", StartUtc = start, EndUtc = start.AddHours(1) },
            new() { Id = "adjacent", Reference = "HIH-ADJACENT", Service = "PhilippineCoach", ServiceEntryId = "private",
                Status = "Confirmed", CoachId = "coach", StartUtc = start.AddHours(2), EndUtc = start.AddHours(3) },
            new() { Id = "overdue", Reference = "HIH-OVERDUE", Service = "PhilippineCoach", ServiceEntryId = "private",
                Status = "Pending", StartUtc = start, EndUtc = start.AddHours(1), ReviewDeadlineUtc = now },
            new() { Id = "missing-coach", Reference = "HIH-MISSING", Service = "KpgaPro", Status = "Confirmed",
                StartUtc = start, EndUtc = start.AddHours(1) }
        ]);
        var classes = db.Database.GetCollection<ClassSessionRecord>("class_sessions");
        var junior = new ClassSessionRecord
        {
            ServiceEntryId = "junior",
            CoachId = "coach",
            StartUtc = start.AddMinutes(30),
            EndUtc = start.AddHours(2)
        };
        await classes.InsertManyAsync([
            junior,
            new() { ServiceEntryId = "junior", StartUtc = start, EndUtc = start.AddHours(1), State = "Released" }
        ]);

        var service = new ReservationService(new(db), new(db), Options.Create(new ReservationPolicy()),
            new FixedClock(now), serviceCatalog: new(db));
        var report = await service.GetCoachRolloutAsync(default);

        Assert.False(report.IndividualSchedulingEnabled);
        Assert.False(report.ClassEnrollmentEnabled);
        Assert.Equal("Select eligible coaches", report.Offerings.Single(x => x.Id == "unconfigured").Status);
        Assert.Equal("No active eligible coach", report.Offerings.Single(x => x.Id == "inactive-roster").Status);
        Assert.Equal("No eligible coach window in the next 30 Manila dates", report.Offerings.Single(x => x.Id == "no-window").Status);
        Assert.Equal("Coach coverage configured", report.Offerings.Single(x => x.Id == "private").Status);
        Assert.Equal(3, report.Commitments.Count);
        Assert.Contains(report.Commitments, x => x.Id == "private-overlap" && x.Issue.StartsWith("Coach overlaps"));
        Assert.Contains(report.Commitments, x => x.Id == "missing-coach" && x.Issue == "No coach assigned");
        Assert.Contains(report.Commitments, x => x.Id == junior.ClassSessionId && x.IsClass && x.Issue.StartsWith("Coach overlaps"));
        Assert.Equal("overdue", Assert.Single(report.OverdueRequests).Id);
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
