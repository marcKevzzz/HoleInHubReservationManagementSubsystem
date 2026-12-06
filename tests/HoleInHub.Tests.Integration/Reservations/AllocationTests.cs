using HoleInHub.Business.Reservations;
using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Data.Reservations;
using HoleInHub.Tests.Integration.Fixtures;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;
namespace HoleInHub.Tests.Integration.Reservations;

[Trait("Category", "Integration")]
public sealed class AllocationTests(MongoDbFixture fixture) : IClassFixture<MongoDbFixture>
{
    private async Task<(ReservationPersistence Store, HoleInHub.Data.Context.IMongoDbContext Context)> Setup()
    {
        Assert.True(fixture.IsServerAvailable, "Start the MongoDB replica set."); var context = fixture.CreateDbContext(); await new Migration_002_Reservations().UpAsync(context.Database, default); return (new ReservationPersistence(context), context);
    }
    private static ReservationRecord Request(string[] ids, string service = "Regular") => new() { AccountId = Guid.NewGuid().ToString("N"), Email = "customer@example.test", IdempotencyKey = Guid.NewGuid().ToString("N"), SubmissionHash = "test", StartUtc = new DateTime(2026, 11, 3, 4, 0, 0, DateTimeKind.Utc), EndUtc = new DateTime(2026, 11, 3, 5, 0, 0, DateTimeKind.Utc), CreatedUtc = DateTime.UtcNow, ReviewDeadlineUtc = DateTime.UtcNow.AddMinutes(30), ResourceIds = ids, Service = service };

    [Fact]
    public async Task BookingMediaMigrationAndBayEditsPreserveOrderAndAnExplicitClear()
    {
        var (store, context) = await Setup();
        var migration = new Migration_034_BookingMedia();
        await migration.UpAsync(context.Database, default);
        var service = new ReservationService(store, new OutboxPersistence(context), Options.Create(new ReservationPolicy()));
        var bay = Assert.Single(await service.GetResourceDirectoryAsync(default), item => item.Id == "bay-2");
        Assert.Equal(new[] { "bays-1-2-3-a", "bays-1-2-3-b" }, bay.BookingClips);
        Assert.Equal("bays-1-2-3-a", bay.BookingCoverClip);
        var change = new BayPresentationEdit("", "", [], [], [])
        {
            BookingClips = ["vip-b", "vip-a"],
            BookingCoverClip = "vip-a"
        };
        Task<bool> Save(BayPresentationEdit edit, long revision) => service.EditBayAsync(
            bay.Id, bay.Name, bay.Service, null, null, null, revision, null, default, edit);
        await Assert.ThrowsAsync<ReservationValidationException>(() => Save(change with { BookingCoverClip = "bays-1-2-3-a" }, bay.Revision));
        Assert.True(await Save(change, bay.Revision));
        var saved = Assert.Single(await service.GetCatalogAsync(default), item => item.Id == bay.Id);
        Assert.Equal(change.BookingClips, saved.BookingClips);
        Assert.Equal(change.BookingCoverClip, saved.BookingCoverClip);
        Assert.True(await Save(change with { BookingClips = [], BookingCoverClip = null }, bay.Revision + 1));
        await migration.UpAsync(context.Database, default);
        var cleared = (await store.GetResourceAsync(bay.Id, default))!;
        Assert.Empty(cleared.BookingClips!);
        Assert.Null(cleared.BookingCoverClip);
        Assert.Equal(bay.Revision + 2, cleared.Revision);
    }

    [Fact]
    public async Task BayPhotosSaveInOrderAndStaleOrForeignPhotoChangesLeaveTheGalleryIntact()
    {
        var (store, context) = await Setup();
        var service = new ReservationService(store, new OutboxPersistence(context), Options.Create(new ReservationPolicy()));
        byte[] first = [0xff, 0xd8, 0xff, 0, 0, 0, 0, 0, 0, 0, 0, 1];
        byte[] second = [0xff, 0xd8, 0xff, 0, 0, 0, 0, 0, 0, 0, 0, 2];
        var photos = new BayPresentationEdit("Near reception", "Practice bay", [], ["upload:1", "upload:0"], [first, second]);
        await service.AddBayAsync("practice", "Practice", "Regular", null, null, null, default, photos);

        var bay = Assert.Single(await service.GetCatalogAsync(default), x => x.Id == "practice");
        Assert.True(bay.HasSavedPresentation);
        Assert.Equal("Near reception", bay.Location);
        Assert.Equal("Practice bay", bay.Description);
        Assert.Equal(2, bay.Images.Length);
        var media = new HoleInHub.Data.Services.ServiceCatalogPersistence(context);
        var cover = await media.ImageAsync(bay.Images[0].Split('/')[^1], default);
        Assert.Equal(second, cover!.Content);

        Task<bool> Edit(BayPresentationEdit change, long revision) =>
            service.EditBayAsync("practice", "Practice", "Regular", null, null, null, revision, null, default, change);

        var cleared = new BayPresentationEdit("", "", [], [], []);
        await Assert.ThrowsAsync<ReservationValidationException>(() => Edit(cleared, 99));
        await Assert.ThrowsAsync<ReservationValidationException>(() => Edit(cleared with { Images = ["/media/services/foreign"] }, 0));
        Assert.Equal(bay.Images, (await store.GetResourceAsync("practice", default))!.Images);
        Assert.True(await Edit(cleared, 0));
        var after = Assert.Single(await service.GetResourceDirectoryAsync(default), x => x.Id == "practice");
        Assert.True(after.HasSavedPresentation);
        Assert.Empty(after.Images);
    }

    [Fact]
    public async Task StandaloneLessonIsRejectedAndAnIndividualBayHoldPreventsWholeShopCheckout()
    {
        var (store, context) = await Setup();
        var policy = Options.Create(new ReservationPolicy
        {
            Approved = true,
            DurationsApproved = true,
            ReviewStart = TimeSpan.FromHours(10),
            ReviewEnd = TimeSpan.FromHours(22),
            ReviewDays = [1, 2],
            StaffEmails = ["staff@example.test"],
            DemoPaymentsEnabled = true
        });
        var service = new ReservationService(store, new OutboxPersistence(context), policy, new AllocationClock());
        var date = new DateOnly(2026, 11, 17);
        var start = new TimeOnly(15, 0);
        await context.Database.GetCollection<ScheduleBlock>("schedule_blocks").InsertOneAsync(new()
        {
            Id = "maintenance",
            ResourceIds = ["bay-1"],
            StartUtc = new DateTime(2026, 11, 17, 7, 0, 0, DateTimeKind.Utc),
            EndUtc = new DateTime(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc)
        });
        var lesson = new SubmitReservationRequest
        {
            Service = "KpgaGroup",
            Date = date,
            StartTime = start,
            Attendees = 6,
            FirstName = "Casey",
            LastName = "Player",
            Phone = "09123456789",
            ContactBirthdate = new(1990, 1, 1),
            PrivacyAccepted = true,
            IdempotencyKey = "lesson-program"
        };
        await Assert.ThrowsAsync<ReservationValidationException>(() => service.ValidateSubmissionAsync(lesson, false, default));
        await Assert.ThrowsAsync<ReservationValidationException>(() => service.SubmitAsync(lesson, "customer", "customer@example.test", default));
        lesson.Service = "Regular";
        lesson.ResourceIds = ["bay-2"];
        await service.ValidateSubmissionAsync(lesson, false, default);
        var booked = await service.SubmitAsync(lesson, "customer", "customer@example.test", default);
        Assert.Equal("bay-2", Assert.Single(booked.ResourceIds));
        Assert.Equal(booked.Id, (await service.SubmitAsync(lesson, "customer", "customer@example.test", default)).Id);
        await context.Database.GetCollection<ScheduleBlock>("schedule_blocks").InsertOneAsync(new()
        {
            Id = "morning-only",
            ResourceIds = ["bay-1"],
            StartUtc = new DateTime(2026, 11, 18, 2, 0, 0, DateTimeKind.Utc),
            EndUtc = new DateTime(2026, 11, 18, 7, 0, 0, DateTimeKind.Utc)
        });
        var calendar = await service.GetWholeShopCalendarAsync(2026, 11, null, default);
        Assert.All(calendar.Single(day => day.Date == date).Sessions, session => Assert.False(session.Available));
        var followingDay = calendar.Single(day => day.Date == date.AddDays(1));
        Assert.True(followingDay.Sessions.Single(session => session.StartMinute == 900).Available);
        Assert.False(followingDay.Sessions.Single(session => session.StartMinute == 600).Available);
        await context.Database.GetCollection<ScheduleBlock>("schedule_blocks").UpdateOneAsync(x => x.Id == "maintenance",
            Builders<ScheduleBlock>.Update.Set(x => x.ReleasedUtc, new AllocationClock().GetUtcNow().UtcDateTime));

        var conflict = await Assert.ThrowsAsync<ReservationValidationException>(() =>
            service.GetQuoteAsync(date, start, 360, "WholeShop", null, 8, true, default));
        Assert.Equal(BookingRules.WholeShopUnavailable, conflict.Message);
        Assert.Equal(nameof(SubmitReservationRequest.StartTime), conflict.Field);
        lesson.Service = "WholeShop";
        lesson.DurationMinutes = 360;
        lesson.IdempotencyKey = "whole-shop";
        lesson.ResourceIds = (await service.GetCatalogAsync(default)).Select(bay => bay.Id).ToArray();
        var writeConflict = await Assert.ThrowsAsync<ReservationValidationException>(() =>
            service.SubmitAsync(lesson, "customer", "customer@example.test", default, demoAllowed: true));
        Assert.Equal(BookingRules.WholeShopUnavailable, writeConflict.Message);
    }

    [Theory]
    [InlineData("ChristmasWholeShop", 40000, 8)]
    [InlineData("ChristmasRegularBays", 25000, 6)]
    [InlineData("ChristmasVipBays", 14000, 2)]
    public async Task SaturdayRentalHoldsIncludedBaysUntilDepositOrExpiry(string entryId, int total, int bayCount)
    {
        var (store, context) = await Setup();
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        await new Migration_028_SeasonalRentals().UpAsync(context.Database, default);
        var catalogStore = new HoleInHub.Data.Services.ServiceCatalogPersistence(context);
        var catalog = new HoleInHub.Business.Services.ServiceCatalog(catalogStore);
        var date = new DateOnly(2026, 11, 21);
        var draft = (await catalog.GetAsync(entryId, default))!;
        await catalog.SetStateAsync(entryId, draft.Revision, Guid.NewGuid().ToString("N"), "activate", "admin", default, date, date);
        var clock = new AllocationClock();
        var service = new ReservationService(store, new OutboxPersistence(context), Options.Create(new ReservationPolicy
        {
            Approved = true,
            DurationsApproved = true,
            ReviewStart = TimeSpan.FromHours(10),
            ReviewEnd = TimeSpan.FromHours(22),
            ReviewDays = [6],
            StaffEmails = ["staff@example.test"],
            DemoPaymentsEnabled = true
        }), clock, serviceCatalog: catalogStore);
        var request = new SubmitReservationRequest
        {
            Service = "WholeShop",
            ServiceEntryId = entryId,
            Date = date,
            StartTime = new(12, 0),
            DurationMinutes = 480,
            FirstName = "Casey",
            LastName = "Player",
            Phone = "09123456789",
            Attendees = 4,
            ContactBirthdate = new(1990, 1, 1),
            PrivacyAccepted = true,
            ResourceIds = (await service.GetRentalBaysAsync(entryId, default)).Select(b => b.Id).ToArray(),
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
        await service.ValidateSubmissionAsync(request, true, default);
        var hold = await service.SubmitAsync(request, "customer", "customer@example.test", default, demoAllowed: true);
        Assert.Equal("Pending", hold.Status);
        Assert.Equal(total, hold.RentalTotal);
        Assert.Equal(total / 2, hold.DepositAmount);
        Assert.Equal(bayCount, hold.ResourceIds.Length);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddHours(1), hold.ReviewDeadlineUtc);
        await Assert.ThrowsAsync<ReservationValidationException>(() => service.ValidateSubmissionAsync(request, true, default));
        await store.ExpireAsync(hold.ReviewDeadlineUtc, [], default);
        Assert.Equal("Expired", (await store.ByIdAsync(hold.Id, default))!.Status);
        request.IdempotencyKey = Guid.NewGuid().ToString("N");
        await service.ValidateSubmissionAsync(request, true, default);
        var retry = await service.SubmitAsync(request, "customer", "customer@example.test", default, demoAllowed: true);
        Assert.True(await service.DemoPaymentAsync(retry.Id, "success", true, default));
        Assert.Equal("Confirmed", (await store.ByIdAsync(retry.Id, default))!.Status);
    }

    private sealed class AllocationClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 16, 4, 0, 0, TimeSpan.Zero);
    }
    [Fact]
    public async Task StaffScheduleUsesManilaDayAndShowsSharedBookingsCancellationsAndTargetedBlocks()
    {
        var (store, context) = await Setup();
        var service = new ReservationService(store, new OutboxPersistence(context), Options.Create(new ReservationPolicy()));
        var booking = Request(["bay-1", "bay-2"]);
        booking.Reference = "HIH-SCHEDULE";
        booking.Status = "Confirmed";
        var cancelled = Request(["bay-1"]);
        cancelled.Reference = "HIH-CANCELLED";
        cancelled.Status = "Cancelled";
        var day = new DateOnly(2026, 11, 3);
        var midnightUtc = new DateTime(2026, 11, 2, 16, 0, 0, DateTimeKind.Utc);
        await context.Database.GetCollection<ReservationRecord>("reservations").InsertManyAsync([booking, cancelled]);
        await context.Database.GetCollection<ScheduleBlock>("schedule_blocks").InsertManyAsync([
            new() { Id = "ends-at-midnight", StartUtc = midnightUtc.AddHours(-1), EndUtc = midnightUtc },
            new() { Id = "bay-one-maintenance", ResourceIds = ["bay-1"], StartUtc = midnightUtc.AddHours(1), EndUtc = midnightUtc.AddHours(2) },
            new() { Id = "venue-closure", StartUtc = midnightUtc.AddHours(2), EndUtc = midnightUtc.AddHours(3) }
        ]);

        var schedule = await service.GetStaffScheduleAsync(day, default);
        var shared = schedule.Where(bay => bay.Entries.Any(entry => entry.ReservationId == booking.Id)).ToArray();
        Assert.Equal(2, shared.Length);
        var cancelledEntry = Assert.Single(shared[0].Entries, entry => entry.ReservationId == cancelled.Id);
        Assert.Equal("Cancelled", cancelledEntry.Status);
        Assert.False(cancelledEntry.HoldsCapacity);
        Assert.False(cancelledEntry.CanMove);
        Assert.Equal(new[] { 1, 2 }, shared[0].Entries.Where(entry => entry.Status == "Blocked").Select(entry => entry.Start.Hour));
        Assert.Equal(new[] { 2 }, shared[1].Entries.Where(entry => entry.Status == "Blocked").Select(entry => entry.Start.Hour));
        Assert.Equal(booking.Id, await service.FindStaffBookingAsync(booking.Reference, default));
        Assert.Null(await service.FindStaffBookingAsync("HIH-SCHED", default));
    }

    [Fact]
    public async Task SubmissionReceiptIsDeliverableBeforeAndAfterStaffChangesTheStatus()
    {
        var (store, context) = await Setup();
        var request = Request(["bay-1"]);
        request.StartUtc = DateTime.UtcNow.AddHours(2);
        request.EndUtc = request.StartUtc.AddHours(1);
        await store.InsertAsync(request, default);
        var receipt = await context.Database.GetCollection<OutboxRecord>("outbox").Find(x => x.Id == request.Id + ":submitted").SingleAsync();
        var outbox = new OutboxPersistence(context);
        Assert.Null(receipt.RequiredStatus);
        Assert.True(await outbox.IsEligibleAsync(receipt, default));
        Assert.True(await store.TransitionAsync(request.Id, "approve", "staff", DateTime.UtcNow, [], default));
        Assert.True(await outbox.IsEligibleAsync(receipt, default));
        var staleAlert = new OutboxRecord { ReservationId = request.Id, RequiredStatus = "Pending" };
        Assert.False(await outbox.IsEligibleAsync(staleAlert, default));
        Assert.False(await outbox.IsEligibleAsync(new OutboxRecord { ReservationId = "missing" }, default));
    }

    [Fact]
    public async Task AssistedBookingConfirmsWithoutCustomerOwnershipAndCannotDoubleBook()
    {
        var (store, context) = await Setup();
        await new Migration_004_BookingProcess().UpAsync(context.Database, default);
        await new AccountsMigration().UpAsync(context.Database, default);
        await new Migration_005_GoogleAccounts().UpAsync(context.Database, default);
        await new Migration_006_SchemaHardening().UpAsync(context.Database, default);
        await new Migration_010_StaffAssistedReservations().UpAsync(context.Database, default);
        var service = new ReservationService(store, new OutboxPersistence(context), Options.Create(new ReservationPolicy()));
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2));
        var request = new StaffBookingRequest("bay-2", day, new TimeOnly(13, 0), 60, "Alex", "Santos", "09175550123", 4, "Walk-in", "front-desk-test");

        var saved = await service.CreateStaffBookingAsync(request, "employee", default);
        var record = (await store.ByIdAsync(saved.Id, default))!;
        Assert.Equal("Confirmed", record.Status);
        Assert.Equal("employee", Assert.Single(record.History).Actor);
        Assert.Equal("Walk-in", record.BookingSource);
        Assert.Null(record.CustomerAccountId);
        Assert.Null(record.AccessTokenHash);
        Assert.Null(await store.OwnedAsync("employee", saved.Id, default));
        Assert.Equal(0, await context.Database.GetCollection<OutboxRecord>("outbox").CountDocumentsAsync(FilterDefinition<OutboxRecord>.Empty));
        Assert.Equal(saved.Id, (await service.CreateStaffBookingAsync(request, "employee", default)).Id);
        await Assert.ThrowsAsync<ReservationValidationException>(() => service.CreateStaffBookingAsync(request with { Attendees = 5 }, "employee", default));
        await Assert.ThrowsAsync<ReservationValidationException>(() => service.CreateStaffBookingAsync(request with { IdempotencyKey = "other" }, "other-employee", default));
        var publicRecord = Request(["bay-3"]);
        publicRecord.Email = "";
        publicRecord.Reference = "HIH-MISSING-EMAIL";
        publicRecord.Attendees = 1;
        await Assert.ThrowsAsync<MongoWriteException>(() => store.InsertAsync(publicRecord, default));
    }

    [Fact]
    public async Task ConcurrentOverlapsHaveOneWinner()
    {
        var (store, _) = await Setup();
        var start = DateTime.UtcNow.Date.AddDays(1).AddHours(4);
        async Task<bool> Attempt()
        {
            var request = Request(["bay-1"]);
            request.StartUtc = start;
            request.EndUtc = start.AddHours(1);
            try { await store.InsertAsync(request, default); return true; }
            catch (AllocationConflictException) { return false; }
        }
        var results = await Task.WhenAll(Attempt(), Attempt()); Assert.Single(results, x => x);
    }
    [Fact]
    public async Task RetiringBayAndTakingFutureBookingCannotBothSucceed()
    {
        var (store, _) = await Setup();
        var now = DateTime.UtcNow;
        var request = Request(["bay-1"]);
        request.StartUtc = now.AddDays(1);
        request.EndUtc = request.StartUtc.AddHours(1);
        async Task<bool> Book()
        {
            try { await store.InsertAsync(request, default); return true; }
            catch (AllocationConflictException) { return false; }
        }
        async Task<bool> Retire()
        {
            try { return await store.SetResourceActiveAsync("bay-1", false, now, default); }
            catch (AllocationConflictException) { return false; }
        }
        var results = await Task.WhenAll(Book(), Retire());
        Assert.Single(results, success => success);
        Assert.Equal(results[0], (await store.ReadResourceDirectoryAsync(default)).Single(x => x.Id == "bay-1").Active);
    }

    [Fact]
    public async Task EditingBayPreservesIdRejectsStaleEditsAndProtectsFutureAllocations()
    {
        var (store, _) = await Setup();
        var now = DateTime.UtcNow;
        Assert.True(await store.EditResourceAsync(new() { Id = "bay-1", Name = "Practice bay", Service = "Regular" }, 0, now, default));
        var renamed = (await store.ReadResourceDirectoryAsync(default)).Single(x => x.Id == "bay-1");
        Assert.Equal("Practice bay", renamed.Name);
        await Assert.ThrowsAsync<AllocationConflictException>(() => store.EditResourceAsync(new() { Id = "bay-1", Name = "Stale", Service = "Regular" }, 0, now, default));
        var request = Request(["bay-1"]);
        request.StartUtc = now.AddDays(1);
        request.EndUtc = request.StartUtc.AddHours(1);
        await store.InsertAsync(request, default);
        await Assert.ThrowsAsync<AllocationConflictException>(() => store.EditResourceAsync(new() { Id = "bay-1", Name = "VIP practice", Service = "VIP" }, 1, now, default));
        Assert.True(await store.EditResourceAsync(new() { Id = "bay-1", Name = "Practice room", Service = "Regular", MaxPlayers = 4 }, 1, now, default));
        Assert.True(await store.EditResourceAsync(new() { Id = "bay-2", Name = "VIP room", Service = "VIP" }, 0, now, default));
        Assert.False(await store.EditResourceAsync(new() { Id = "missing", Name = "Missing", Service = "VIP" }, 0, now, default));
    }
    [Fact]
    public async Task MultiBayFailureDoesNotPartiallyHold()
    {
        var (store, _) = await Setup();
        var start = DateTime.UtcNow.Date.AddDays(1).AddHours(4);
        ReservationRecord FutureRequest(string[] bays)
        {
            var request = Request(bays);
            request.StartUtc = start;
            request.EndUtc = start.AddHours(1);
            return request;
        }
        await store.InsertAsync(FutureRequest(["bay-1"]), default);
        await Assert.ThrowsAsync<AllocationConflictException>(() => store.InsertAsync(FutureRequest(["bay-1", "bay-2"]), default));
        await store.InsertAsync(FutureRequest(["bay-2"]), default);
    }
    [Fact]
    public async Task EightHourCalendarAndQuoteRespectFinalHalfHourAndAdjacentBookings()
    {
        var (store, context) = await Setup();
        await new Migration_008_ServiceCatalog().UpAsync(context.Database, default);
        await new Migration_028_SeasonalRentals().UpAsync(context.Database, default);
        var date = new DateOnly(2026, 11, 17);
        var entryId = HoleInHub.Data.Services.SeasonalRental.Whole;
        var entries = context.Database.GetCollection<HoleInHub.Data.Services.ServiceCatalogRecord>("service_catalog");
        await entries.UpdateOneAsync(x => x.Id == entryId, Builders<HoleInHub.Data.Services.ServiceCatalogRecord>.Update
            .Set(x => x.SeasonStart, date).Set(x => x.SeasonEnd, date).Set(x => x.Active, true));
        var service = new ReservationService(store, new OutboxPersistence(context),
            Options.Create(new ReservationPolicy { DemoPaymentsEnabled = true }), new AllocationClock(),
            serviceCatalog: new HoleInHub.Data.Services.ServiceCatalogPersistence(context));
        var booking = Request(["bay-1"]);
        booking.StartUtc = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
        booking.EndUtc = booking.StartUtc.AddMinutes(30);
        await store.InsertAsync(booking, default);
        var days = await service.GetWholeShopCalendarAsync(2026, 11, entryId, default);
        var windows = days.Single(day => day.Date == date).Sessions;
        Assert.True(windows.Single(window => window.StartMinute == 600).Available);
        Assert.False(windows.Single(window => window.StartMinute == 630).Available);
        Assert.All(days.Where(day => day.Date != date).SelectMany(day => day.Sessions), window => Assert.False(window.Available));
        await Assert.ThrowsAsync<ReservationValidationException>(() => service.GetQuoteAsync(date, new TimeOnly(10, 30), 480, "WholeShop", entryId, 8, true, default));
    }

    [Fact]
    public async Task SeasonalRentalAndFinalHalfHourBookingHaveOneWinner()
    {
        var (store, _) = await Setup();
        var rental = Request([], "WholeShop");
        rental.ServiceEntryId = HoleInHub.Data.Services.SeasonalRental.Regular;
        rental.EndUtc = rental.StartUtc.AddHours(8);
        var individual = Request(["bay-2"]);
        individual.StartUtc = rental.EndUtc.AddMinutes(-30);
        individual.EndUtc = rental.EndUtc;
        async Task<bool> Attempt(ReservationRecord request)
        {
            try { await store.InsertAsync(request, default); return true; }
            catch (AllocationConflictException) { return false; }
        }
        var results = await Task.WhenAll(Attempt(rental), Attempt(individual));
        Assert.Single(results, won => won);
        var vip = Request([], "WholeShop");
        vip.ServiceEntryId = HoleInHub.Data.Services.SeasonalRental.Vip;
        vip.EndUtc = rental.EndUtc;
        Assert.Equal(new[] { "vip-7", "vip-8" }, (await store.InsertAsync(vip, default)).ResourceIds);
    }

    [Fact]
    public async Task WholeShopBlocksVipAndRegular()
    {
        var (store, _) = await Setup(); await store.InsertAsync(Request([], "WholeShop"), default); await Assert.ThrowsAsync<AllocationConflictException>(() => store.InsertAsync(Request(["vip-7"], "VIP"), default)); await Assert.ThrowsAsync<AllocationConflictException>(() => store.InsertAsync(Request(["bay-1"]), default));
    }
    [Fact]
    public async Task RetriesReturnOriginalReservation()
    {
        var (store, _) = await Setup(); var request = Request(["bay-1"]); var first = await store.InsertAsync(request, default); var second = await store.InsertAsync(request, default); Assert.Equal(first.Id, second.Id);
    }
    [Fact]
    public async Task ExpiryReleasesCapacityAndWritesNotificationsOnce()
    {
        var (store, context) = await Setup(); var request = Request(["bay-1"]); request.ReviewDeadlineUtc = DateTime.UtcNow.AddMinutes(-1); await store.InsertAsync(request, default); await store.ExpireAsync(request.StartUtc, ["staff@example.test"], default); await store.ExpireAsync(request.StartUtc, ["staff@example.test"], default); Assert.Equal("Expired", (await store.OwnedAsync(request.AccountId, request.Id, default))!.Status); Assert.Equal(3, await context.Database.GetCollection<OutboxRecord>("outbox").CountDocumentsAsync(FilterDefinition<OutboxRecord>.Empty)); await store.InsertAsync(Request(["bay-1"]), default);
    }
    [Fact]
    public async Task CatalogMutationContendsWithWholeShop()
    {
        var (store, _) = await Setup(); var request = Request([], "WholeShop"); request.StartUtc = DateTime.UtcNow.AddDays(1); request.EndUtc = request.StartUtc.AddHours(1);
        async Task<bool> Book() { try { await store.InsertAsync(request, default); return true; } catch (AllocationConflictException) { return false; } }
        async Task<bool> Add() { try { await store.AddResourceAsync(new ResourceRecord { Id = "private", Name = "Private", Service = "Private" }, default); return true; } catch (AllocationConflictException) { return false; } }
        var results = await Task.WhenAll(Book(), Add()); Assert.True(results[0]); if (results[1]) { Assert.Contains("private", (await store.OwnedAsync(request.AccountId, request.Id, default))!.ResourceIds); }
    }
    [Fact]
    public async Task OutboxClaimsAreExclusiveAndRetryable()
    {
        var (_, context) = await Setup(); var outbox = new OutboxPersistence(context); var now = DateTime.UtcNow; await outbox.EnqueueAsync(new OutboxRecord { Id = "email", Recipient = "customer@example.test", DueUtc = now }, default);
        var claims = await Task.WhenAll(outbox.ClaimAsync(now, default), outbox.ClaimAsync(now, default)); var claimed = Assert.Single(claims, x => x != null)!;
        await outbox.RetryAsync(claimed.Id, claimed.LeaseToken!, now, default); Assert.Null(await outbox.ClaimAsync(now, default)); var retried = await outbox.ClaimAsync(now.AddMinutes(3), default); Assert.NotNull(retried); await outbox.CompleteAsync(retried.Id, retried.LeaseToken!, default); Assert.Null(await outbox.ClaimAsync(now.AddHours(1), default));
    }
    [Fact]
    public async Task PendingAlertsAreDeduplicatedAndStaleAlertsSuppressed()
    {
        var (store, context) = await Setup(); var outbox = new OutboxPersistence(context); var request = Request(["bay-1"]); request.CreatedUtc = DateTime.UtcNow.AddMinutes(-26); request.ReviewDeadlineUtc = DateTime.UtcNow.AddMinutes(4);
        request.StartUtc = DateTime.UtcNow.AddHours(2); request.EndUtc = request.StartUtc.AddHours(1); await store.InsertAsync(request, default);
        var service = new HoleInHub.Business.Reservations.ReservationService(store, outbox, Microsoft.Extensions.Options.Options.Create(new HoleInHub.Business.Reservations.ReservationPolicy { StaffEmails = ["staff@example.test"] })); await service.ProcessPendingAsync(default); await service.ProcessPendingAsync(default);
        var message = Assert.Single(await context.Database.GetCollection<OutboxRecord>("outbox").Find(x => x.RequiredStatus == "Pending").ToListAsync()); Assert.Contains("review25", message.Id); Assert.True(await outbox.IsEligibleAsync(message, default)); await store.ExpireAsync(request.StartUtc, ["staff@example.test"], default); Assert.False(await outbox.IsEligibleAsync(message, default));
    }
    [Fact]
    public async Task ClosureRejectsSubmission()
    {
        var (store, context) = await Setup(); var request = Request(["bay-1"]); await context.Database.GetCollection<ScheduleBlock>("schedule_blocks").InsertOneAsync(new ScheduleBlock { Id = "closure", StartUtc = request.StartUtc, EndUtc = request.EndUtc }); await Assert.ThrowsAsync<AllocationConflictException>(() => store.InsertAsync(request, default));
    }
}


