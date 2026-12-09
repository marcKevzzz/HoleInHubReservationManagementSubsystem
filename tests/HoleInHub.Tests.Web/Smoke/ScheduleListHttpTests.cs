using System.Net;
using System.Text.RegularExpressions;
using HoleInHub.Business.Reservations;
using HoleInHub.Data.Context;
using HoleInHub.Data.Reservations;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

public sealed partial class StaffBlockHttpTests
{
    [Theory]
    [InlineData("", HttpStatusCode.Unauthorized)]
    [InlineData("Customer", HttpStatusCode.Forbidden)]
    public async Task ScheduleListRequiresWorkspaceAccess(string role, HttpStatusCode expected)
    {
        await using var factory = Factory("test_schedule_list_access");
        using var client = Client(factory, role);
        Assert.Equal(expected, (await client.GetAsync("/staff/reservations/list")).StatusCode);
    }

    [Fact, Trait("Category", "Integration")]
    public async Task ScheduleListPagesAllStatusesAcrossManilaDatesAndRestoresThePageFromDetails()
    {
        var database = "test_schedule_list_" + Guid.NewGuid().ToString("N");
        await using var factory = Factory(database);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        using var client = Client(factory, "Staff");
        const string range = "/staff/reservations/list?from=2026-11-10&to=2026-11-11";
        try
        {
            var emptyTimeline = await client.GetStringAsync("/staff?date=2026-11-10");
            Assert.Contains("There are no bays", emptyTimeline);
            Assert.Contains("aria-label=\"Timeline\" title=\"Timeline\"", emptyTimeline);
            Assert.Contains("aria-label=\"List\" title=\"List\"", emptyTimeline);
            Assert.Contains("No reservations in this date range", await client.GetStringAsync(range));
            using var admin = Client(factory, "Admin");
            var adminNavigation = await admin.GetStringAsync(range);
            Assert.Contains("data-nav-layout=\"api-keys\"", adminNavigation);
            Assert.Contains("data-nav-layout=\"api-logs\"", adminNavigation);
            Assert.Contains("data-staff-nav-template=\"api-keys\"", adminNavigation);
            Assert.Contains("data-staff-nav-template=\"api-logs\"", adminNavigation);
            Assert.Contains("data-nav-layout=\"settlement\"", adminNavigation);
            Assert.Contains("data-staff-nav-template=\"settlement\"", adminNavigation);
            using var manager = Client(factory, "Manager");
            var managerNavigation = await manager.GetStringAsync(range);
            Assert.Contains("data-staff-nav-template=\"resources\"", managerNavigation);
            Assert.Contains("data-staff-nav-template=\"services\"", managerNavigation);
            Assert.DoesNotContain("data-staff-nav-template=\"api-keys\"", managerNavigation);
            Assert.Contains("Choose a valid start date", await client.GetStringAsync("/staff/reservations/list?from=nope&to=2026-11-11"));
            Assert.Contains("Choose a start date on or before", await client.GetStringAsync("/staff/reservations/list?from=2026-11-12&to=2026-11-11"));

            var start = new DateTime(2026, 11, 9, 16, 0, 0, DateTimeKind.Utc);
            var end = start.AddDays(2);
            string[] statuses = ["Pending", "Confirmed", "Rejected", "Cancelled", "Completed", "Checked-In", "No-show", "Expired"];
            ReservationRecord Booking(int i, DateTime from, DateTime to) => new()
            {
                Id = $"row-{i:D2}",
                Reference = $"HIH-LIST-{i:D2}",
                FirstName = "Alex",
                LastName = "Santos",
                Service = "Regular",
                Status = statuses[i % statuses.Length],
                StartUtc = from,
                EndUtc = to,
                ReviewDeadlineUtc = end,
                ResourceIds = ["bay-1", "bay-2"],
                ResourceNames = new() { ["bay-1"] = "Bay One" }
            };
            var rows = Enumerable.Range(1, 19).Reverse().Select(i => Booking(i, start.AddHours(14), start.AddHours(15))).ToList();
            rows.Add(Booking(0, start.AddHours(-1), start.AddMinutes(1)));
            rows.Add(Booking(20, end.AddMinutes(-1), end.AddHours(1)));
            rows.Add(Booking(21, start.AddHours(-1), start));
            rows.Add(Booking(22, end, end.AddHours(1)));
            rows.Single(row => row.Id == "row-07").CustomerAccountId = "schedule-customer";
            rows.Single(row => row.Id == "row-01").CancellationRequested = true;
            rows.Single(row => row.Id == "row-01").History = [new() { Status = "Cancellation requested", Reason = "Travel plans changed", AtUtc = start }];
            rows.Single(row => row.Id == "row-03").History =
            [
                new() { Status = "Cancellation requested", Reason = "Group cannot attend", AtUtc = start },
                new() { Status = "Cancelled", AtUtc = start.AddMinutes(1) }
            ];
            await new HoleInHub.Data.Accounts.AccountPersistence(context).SaveProfilePhotoAsync(
                "schedule-customer", "image/png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a93sAAAAASUVORK5CYII="), default);
            await context.Database.GetCollection<ReservationRecord>("reservations").InsertManyAsync(rows);
            await scope.ServiceProvider.GetRequiredService<ReservationService>().ProcessPendingAsync(default);

            var timeline = WebUtility.HtmlDecode(await client.GetStringAsync("/staff?date=2026-11-10"));
            var cancelledBars = Regex.Matches(timeline, """(?s)<a class="staff-timeline-bar"[^>]*data-status="Cancelled" data-holds-capacity="false"[^>]*data-booking-id="row-03"[^>]*>.*?</a>""");
            Assert.Equal(2, cancelledBars.Count);
            Assert.All(cancelledBars, bar =>
            {
                Assert.Contains("Cancelled · HIH-LIST-03", bar.Value);
                Assert.Contains("d=\"m6 6 12 12M18 6 6 18\"", bar.Value);
            });

            var first = WebUtility.HtmlDecode(await client.GetStringAsync(range));
            Assert.Contains("21 reservations", first);
            Assert.Equal(Enumerable.Range(0, 20).Select(i => $"HIH-LIST-{i:D2}"),
                Regex.Matches(first, "HIH-LIST-[0-9]{2}").Select(match => match.Value));
            Assert.Contains("Bay One, bay-2", first);
            Assert.Contains("/staff/profile/photos/schedule-customer", first);
            Assert.Matches("class=\"person-avatar\"[^>]*>\\s*AS\\s*</span>", first);
            var queue = await client.GetStringAsync("/staff/review-queue/expired?day=2026-11-10");
            Assert.Contains("/staff/profile/photos/schedule-customer", queue);
            Assert.Contains("9 Nov 2026, 11:00 PM", first);
            foreach (var status in statuses) { Assert.Contains($"data-status=\"{status}\"", first); }
            Assert.Matches("(?s)HIH-LIST-00</a>(?:(?!</tr>).)*data-status=\"Expired\"", first);

            var checkedIn = WebUtility.HtmlDecode(await client.GetStringAsync(range + "&status=Checked-In"));
            Assert.Contains("2 reservations", checkedIn);
            Assert.Equal(new[] { "HIH-LIST-05", "HIH-LIST-13" },
                Regex.Matches(checkedIn, "HIH-LIST-[0-9]{2}").Select(match => match.Value));
            Assert.Contains("name=\"status\" value=\"Checked-In\"", checkedIn);
            Assert.Contains("Choose a listed reservation status", await client.GetStringAsync(range + "&status=Unknown"));
            Assert.Contains("Clear status filter", await client.GetStringAsync(range + "&status=Awaiting%20settlement"));

            var second = WebUtility.HtmlDecode(await client.GetStringAsync(range + "&page=2"));
            Assert.Contains("Page 2 of 2", second);
            Assert.Equal("HIH-LIST-20", Assert.Single(Regex.Matches(second, "HIH-LIST-[0-9]{2}")).Value);
            Assert.Contains("12 Nov 2026, 1:00 AM", second);
            var detailLink = Regex.Match(second, "href=\"([^\"]+)\">HIH-LIST-20</a>").Groups[1].Value;
            var details = WebUtility.HtmlDecode(await client.GetStringAsync(detailLink));
            Assert.Contains($"href=\"{range}&page=2\"", details);
            Assert.Contains("Back to schedule list", details);
            var cancellations = WebUtility.HtmlDecode(await client.GetStringAsync("/staff/cancellations?view=all&day=2026-11-10"));
            Assert.Contains("All categories", cancellations);
            Assert.Contains("HIH-LIST-01", cancellations);
            Assert.Contains("HIH-LIST-03", cancellations);
            Assert.Contains("Travel plans changed", cancellations);
            Assert.Contains("Group cannot attend", cancellations);
            var cancellationDetails = await client.GetStringAsync("/staff/review/Details/row-03?fromQueue=true&filter=all-cancellations");
            Assert.Contains("id=\"cancellation-reason-heading\">Cancellation reason", cancellationDetails);
            Assert.Contains("class=\"staff-cancellation-reason\">Group cannot attend", cancellationDetails);
            Assert.DoesNotContain("HIH-LIST-02", cancellations);
            Assert.Contains($"data-nav-layout=\"schedule-list\" href=\"{range}&page=2\"", cancellations);
            await client.GetStringAsync("/staff?date=2026-11-10&view=timeline");
            var afterTimeline = WebUtility.HtmlDecode(await client.GetStringAsync("/staff/cancellations?view=all"));
            Assert.DoesNotContain($"data-nav-layout=\"schedule-list\" href=\"{range}&page=2\"", afterTimeline);

            var annual = await client.GetStringAsync("/staff/reservations/list?from=2026-01-01&to=2026-12-31");
            Assert.Contains("23 reservations", annual);
        }
        finally { await context.Client.DropDatabaseAsync(database); }
    }
}
