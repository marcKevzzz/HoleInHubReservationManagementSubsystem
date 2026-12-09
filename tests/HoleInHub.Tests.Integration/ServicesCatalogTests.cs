using HoleInHub.Business.Reservations;
using HoleInHub.Business.Services;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Data.Reservations;
using HoleInHub.Data.Services;
using HoleInHub.Tests.Integration.Fixtures;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Integration.Services;

[Trait("Category", "Integration")]
public sealed class ServiceCatalogTests(MongoDbFixture fixture) : IClassFixture<MongoDbFixture>
{
    [Fact]
    public async Task ServiceTypePersistsBeforeAssignmentAndRenamesEveryService()
    {
        Assert.True(fixture.IsServerAvailable, "Start the isolated local MongoDB replica set.");
        var context = fixture.CreateDbContext();
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        var catalog = new ServiceCatalog(new ServiceCatalogPersistence(context));
        await catalog.SaveTypeAsync(null, " Practice ", "manager", default);
        Assert.Equal("Practice", Assert.Single(await catalog.GetTypeNamesAsync(default)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.SaveTypeAsync(null, "practice", "manager", default));
        await catalog.SaveTypeAsync(null, "Unused", "manager", default);
        await catalog.RemoveTypeAsync("Unused", default);
        Assert.DoesNotContain("Unused", await catalog.GetTypeNamesAsync(default));

        foreach (var id in new[] { "Regular", "VIP" })
        {
            var service = (await catalog.GetAsync(id, default))!;
            await catalog.SaveAsync(service with { BookingTypeName = "Practice" }, [], "manager", default);
        }
        var stale = (await catalog.GetAsync("Regular", default))!;
        await catalog.SaveTypeAsync("Practice", "Simulator practice", "manager", default);
        Assert.Equal("Simulator practice", Assert.Single(await catalog.GetTypeNamesAsync(default)));
        Assert.Equal(2, (await catalog.GetAllAsync(default)).Count(service => service.BookingTypeName == "Simulator practice"));
        Assert.Equal("VIP", (await catalog.GetAsync("VIP", default))!.BookingService);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.RemoveTypeAsync("Simulator practice", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.SaveAsync(stale, [], "manager", default));
    }

    [Fact]
    public async Task ServiceBayRestrictionsApplyToAvailabilityAndBothBookingModes()
    {
        Assert.True(fixture.IsServerAvailable, "Start the isolated local MongoDB replica set.");
        var context = fixture.CreateDbContext();
        await new Migration_002_Reservations().UpAsync(context.Database, default);
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        var persistence = new ServiceCatalogPersistence(context);
        var catalog = new ServiceCatalog(persistence);
        var entry = (await catalog.GetAsync("Regular", default))!;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            catalog.SaveAsync(entry with { AllowedBayIds = ["missing-bay"] }, [], "admin", default));
        await catalog.SaveAsync(entry with { AllowedBayIds = ["bay-2", "vip-7"] }, [], "admin", default);
        entry = (await catalog.GetAsync(entry.Id, default))!;
        Assert.Equal(new[] { "bay-2", "vip-7" }, entry.AllowedBayIds);

        var policy = Options.Create(new ReservationPolicy
        {
            Approved = true,
            DurationsApproved = true,
            ReviewStart = TimeSpan.FromHours(10),
            ReviewEnd = TimeSpan.FromHours(22),
            ReviewDays = [0, 1, 2, 3, 4, 5, 6],
            StaffEmails = ["staff@example.test"]
        });
        var reservations = new ReservationService(new ReservationPersistence(context), new OutboxPersistence(context),
            policy, serviceCatalog: persistence);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ReservationRules.Manila).DateTime).AddDays(2);
        var start = new TimeOnly(15, 0);
        var available = await reservations.GetAvailabilityAsync(date, start, 60, "Regular", default, entry.Id);
        Assert.Equal(new[] { "bay-2", "vip-7" }, available.Select(bay => bay.Resource.Id));
        var day = await reservations.GetBayDayAsync(date, "Regular", default, entry.Id);
        Assert.Equal(new[] { "bay-2", "vip-7" }, day[900]);

        var request = new SubmitReservationRequest
        {
            Service = "Regular",
            ServiceEntryId = entry.Id,
            Date = date,
            StartTime = start,
            DurationMinutes = 60,
            ResourceIds = ["bay-1"],
            Attendees = 1,
            FirstName = "Casey",
            LastName = "Player",
            Phone = "09123456789",
            PrivacyAccepted = true,
            ContactBirthdate = new(1990, 1, 1),
            IdempotencyKey = "restricted-bay"
        };
        var error = await Assert.ThrowsAsync<ReservationValidationException>(() =>
            reservations.SubmitAsync(request, "customer", "customer@example.test", default));
        Assert.Contains("selected bays", error.Message);

        request.ResourceIds = ["vip-7"];
        var selected = await reservations.SubmitAsync(request, "customer", "customer@example.test", default);
        Assert.Equal("vip-7", Assert.Single(selected.ResourceIds));

        await catalog.SaveAsync(entry with { CustomerSelectsBays = false, AllowedBayIds = ["vip-7"] }, [], "admin", default);
        request.StartTime = start.AddHours(1);
        request.IdempotencyKey = "automatic-vip";
        request.ResourceIds = [];
        var booking = await reservations.SubmitAsync(request, "customer", "customer@example.test", default);
        Assert.Equal("vip-7", Assert.Single(booking.ResourceIds));

        entry = (await catalog.GetAsync(entry.Id, default))!;
        await catalog.SaveAsync(entry with
        {
            CustomerSelectsBays = true,
            AllowedBayIds = ["bay-2", "vip-7"],
            Pricing = new ServicePricing { BaseRate = 600m, VipBayRate = 1000m }
        }, [], "admin", default);
        request.ResourceIds = ["bay-2", "vip-7"];
        request.StartTime = start.AddHours(2);
        request.IdempotencyKey = "merged-bays";
        request.Attendees = 18;
        request.NonPlayerGuests = 3;
        var quote = await reservations.GetQuoteAsync(date, request.StartTime, 60, "Regular", entry.Id, 2, false, default, request.ResourceIds);
        Assert.Equal(1600m, quote.Total);
        Assert.Collection(quote.Lines, line => Assert.StartsWith("Regular", line.Description),
            line => Assert.StartsWith("VIP", line.Description));
        request.QuoteKey = ReservationService.QuoteKey(quote, "Regular", entry.Id, date, request.StartTime, 60, 2);
        await Assert.ThrowsAsync<ReservationValidationException>(() =>
            reservations.SubmitAsync(request, "merged-customer", "merged@example.test", default));
        request.NonPlayerGuests = 4;
        var mixed = await reservations.SubmitAsync(request, "merged-customer", "merged@example.test", default);
        Assert.Equal(1600m, mixed.RentalTotal);
        Assert.Equal(2, mixed.ResourceIds.Length);

        var staffTime = request.StartTime.AddHours(1);
        var staffQuote = await reservations.GetStaffBookingDepositQuoteAsync("VIP", date, staffTime, 60, 2, default, request.ResourceIds);
        Assert.Equal(quote.Total, staffQuote.Total);
        var staff = await reservations.CreateStaffBookingAsync(new StaffBookingRequest("vip-7", date, staffTime, 60,
            "Casey", "Player", "09123456789", 18, "Phone", "staff-merged-bays")
        { AdditionalResourceIds = ["bay-2"], NonPlayerGuests = 4 }, "staff", default);
        Assert.Equal(quote.Total, staff.RentalTotal);
        Assert.Equal(2, staff.ResourceIds.Length);
    }

    [Fact]
    public async Task SavedCoachAvailabilityAndPackagePriceDriveTheBookingQuote()
    {
        Assert.True(fixture.IsServerAvailable, "Start the isolated local MongoDB replica set.");
        var context = fixture.CreateDbContext();
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        var persistence = new ServiceCatalogPersistence(context);
        var catalog = new ServiceCatalog(persistence);
        var saved = (await catalog.GetAsync("KpgaPro", default))!;
        await catalog.SaveAsync(saved with
        {
            AvailabilityRules = [new(2, null, 780, 1020, false, false), new(4, null, 780, 1020, false, false),
                new(null, "2090-11-21", 0, 0, false, true)],
            Pricing = new ServicePricing { BaseRate = 12000m, ClassCount = 6 }
        }, [], "admin", default);

        var reservations = new ReservationService(new ReservationPersistence(context), new OutboxPersistence(context),
            Options.Create(new ReservationPolicy()), serviceCatalog: persistence);
        var saturday = new DateOnly(2090, 11, 18);
        Assert.Equal(DayOfWeek.Saturday, saturday.DayOfWeek);
        await Assert.ThrowsAsync<ReservationValidationException>(() =>
            reservations.GetQuoteAsync(saturday, new(15, 0), 60, "KpgaPro", null, 1, false, default));
        await Assert.ThrowsAsync<ReservationValidationException>(() =>
            reservations.GetQuoteAsync(saturday.AddDays(3), new(15, 0), 60, "KpgaPro", null, 1, false, default));
        var quote = await reservations.GetQuoteAsync(saturday.AddDays(5), new(15, 0), 60, "KpgaPro", null, 1, false, default);
        Assert.Equal(12000m, quote.Total);
        Assert.Contains("6", Assert.Single(quote.Lines).Description);
    }

    [Fact]
    public async Task ReorderingLegacyServicesWithoutRevisionPersistsOrderAndRejectsStaleEdits()
    {
        Assert.True(fixture.IsServerAvailable, "Start the isolated local MongoDB replica set.");
        var context = fixture.CreateDbContext();
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        var collection = context.Database.GetCollection<ServiceCatalogRecord>("service_catalog");
        await collection.UpdateManyAsync(FilterDefinition<ServiceCatalogRecord>.Empty,
            Builders<ServiceCatalogRecord>.Update.Unset(item => item.Revision));
        var catalog = new ServiceCatalog(new ServiceCatalogPersistence(context));
        var original = await catalog.GetAllAsync(default);
        var reordered = original.Reverse().Select(item => new ServicePosition(item.Id, item.Revision)).ToArray();
        await catalog.ReorderAsync(reordered, "admin", default);
        var saved = await catalog.GetAllAsync(default);
        Assert.Equal(reordered.Select(item => item.Id), saved.Select(item => item.Id));
        Assert.All(saved, item => Assert.Equal(1, item.Revision));
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ReorderAsync(
            original.Select(item => new ServicePosition(item.Id, item.Revision)).ToArray(), "admin", default));
    }

    [Fact]
    public async Task CatalogEditsPublishImagesAndDepositsAndRejectStaleChanges()
    {
        Assert.True(fixture.IsServerAvailable, "Start the local MongoDB replica set.");
        var context = fixture.CreateDbContext();
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        var catalog = new ServiceCatalog(new ServiceCatalogPersistence(context));
        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 0];
        var id = Guid.NewGuid().ToString("N");
        var create = new ServiceEdit(id, 0, Guid.NewGuid().ToString("N"), true, "Practice package",
            "A venue offering", "Confirm with venue", "Detailed description", "Regular", "Book", "Book now",
            20, false, "None", 0, [])
        { BookingTypeName = "Practice package" };
        await catalog.SaveTypeAsync(null, create.BookingTypeName, "admin", default);
        await catalog.SaveAsync(create, [png], "admin", default, ["Practice bay.png"]);
        await catalog.SaveAsync(create, [png], "admin", default, ["Practice bay.png"]);
        Assert.DoesNotContain(await catalog.GetActiveAsync(default), item => item.Id == id);
        var saved = (await catalog.GetAsync(id, default))!;
        Assert.Equal("Practice package", saved.BookingTypeName);
        Assert.Single(saved.Images);
        Assert.Equal("Practice bay.png", (await catalog.MediaNamesAsync(saved.Images, default))[saved.Images[0]]);
        var image = await catalog.ImageAsync(saved.Images[0].Split('/').Last(), default);
        Assert.Equal(png, image!.Content);
        var update = saved with
        {
            CommandId = Guid.NewGuid().ToString("N"),
            Active = true,
            DepositType = "Percentage",
            DepositValue = 30,
            CustomerSelectsBays = false,
            BookingClips = ["vip-b", "vip-a"],
            BookingCoverClip = "vip-a"
        };
        await catalog.SaveAsync(update, [], "admin", default);
        var publicItem = Assert.Single(await catalog.GetActiveAsync(default), item => item.Id == id);
        Assert.Contains("30%", publicItem.DepositText);
        Assert.False(publicItem.CustomerSelectsBays);
        Assert.Equal(update.BookingClips, publicItem.BookingClips);
        Assert.Equal(update.BookingCoverClip, publicItem.BookingCoverClip);
        Assert.Equal("/Reservations/Create?service=" + Uri.EscapeDataString($"Regular:{publicItem.Id}"), publicItem.ActionUrl);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.SaveAsync(update with
        { CommandId = Guid.NewGuid().ToString("N"), Title = "Stale" }, [], "admin", default));
        saved = (await catalog.GetAsync(id, default))!;
        await catalog.SetStateAsync(id, saved.Revision, Guid.NewGuid().ToString("N"), "delete", "admin", default);
        Assert.Null(await catalog.GetAsync(id, default));
        Assert.DoesNotContain(await catalog.GetActiveAsync(default), item => item.Id == id);
    }

    [Fact]
    public async Task SeasonalMigrationPreservesLegacyAndSeedsThreeDraftsWithDayRates()
    {
        var context = fixture.CreateDbContext();
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        var migration = new Migration_028_SeasonalRentals();
        await migration.UpAsync(context.Database, default);
        await migration.UpAsync(context.Database, default);
        var catalog = new ServiceCatalogPersistence(context);
        Assert.False((await catalog.GetAsync("WholeShop", default))!.Active);
        foreach (var (id, weekday, weekend) in new[] {
            (SeasonalRental.Whole, 30000, 40000), (SeasonalRental.Regular, 20000, 25000), (SeasonalRental.Vip, 12000, 14000) })
        {
            var entry = (await catalog.GetAsync(id, default))!;
            Assert.False(entry.Active);
            var monday = new DateOnly(2026, 12, 7);
            foreach (var (date, rate) in new[] { (monday, weekday), (monday.AddDays(4), weekend) })
            {
                var quote = HoleInHub.Business.Reservations.ReservationService.PriceBooking(entry, "WholeShop", date, new TimeOnly(12, 0), 480, 1);
                Assert.Equal(rate, quote.Total);
                Assert.Equal(rate / 2, quote.DepositAmount);
            }
        }
    }

    [Fact]
    public async Task MigrationSeedsSixAndRerunPreservesEditsWhileQueriesRefreshAndSortActiveItems()
    {
        Assert.True(fixture.IsServerAvailable, "Start the isolated local MongoDB replica set.");
        var context = fixture.CreateDbContext();
        var migration = new Migration_008_ServiceCatalog();
        await migration.UpAsync(context.Database, default);
        var catalog = new ServiceCatalog(new ServiceCatalogPersistence(context));
        var original = await catalog.GetActiveAsync(default);
        Assert.Equal(new[] { "Regular", "VIP", "PhilippineCoach", "KpgaPro", "KpgaGroup", "WholeShop" }, original.Select(x => x.Id));
        Assert.Equal("/Reservations/Create?service=WholeShop", original.Single(x => x.Id == "WholeShop").ActionUrl);
        Assert.Equal("₱600–₱800 / hour", original[0].RateText);
        Assert.Equal("/Reservations/Create?service=KpgaGroup", original.Single(x => x.Id == "KpgaGroup").ActionUrl);

        var collection = context.Database.GetCollection<ServiceCatalogRecord>("service_catalog");
        await collection.UpdateOneAsync(x => x.Id == "Regular", Builders<ServiceCatalogRecord>.Update.Set(x => x.Active, false));
        await collection.UpdateOneAsync(x => x.Id == "VIP", Builders<ServiceCatalogRecord>.Update
            .Set(x => x.Title, "Venue updated VIP offering").Set(x => x.RateText, "Confirm current rate")
            .Set(x => x.Order, -1).Set(x => x.ImagePath, "//external.example/image.webp"));
        await migration.UpAsync(context.Database, default);
        Assert.Equal(6, await collection.CountDocumentsAsync(FilterDefinition<ServiceCatalogRecord>.Empty));
        var refreshed = await catalog.GetActiveAsync(default);
        Assert.Equal(5, refreshed.Count);
        Assert.Equal("Venue updated VIP offering", refreshed[0].Title);
        Assert.Equal("Confirm current rate", refreshed[0].RateText);
        Assert.Equal("/media/facebook/venue-overview.webp", refreshed[0].ImagePath);
        var indexes = await (await collection.Indexes.ListAsync()).ToListAsync();
        Assert.Contains(indexes, x => x["name"] == "ix_service_catalog_active_order_id");
    }
}
