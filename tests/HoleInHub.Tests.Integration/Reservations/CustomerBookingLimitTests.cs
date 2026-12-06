using HoleInHub.Data.Migrations.Definitions;
using HoleInHub.Data.Reservations;
using HoleInHub.Tests.Integration.Fixtures;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace HoleInHub.Tests.Integration.Reservations;

[Trait("Category", "Integration")]
public sealed class CustomerBookingLimitTests(MongoDbFixture fixture) : IClassFixture<MongoDbFixture>
{
    [Fact]
    public async Task VerifiedIdentityBlocksOverlapsAndConcurrentFourthHoldButAllowsReplayAndReleasedHolds()
    {
        Assert.True(fixture.IsServerAvailable, "Start the MongoDB replica set.");
        var context = fixture.CreateDbContext();
        foreach (var migration in MongoDbFixture.Migrations.Where(x => x is not Migration_039_CustomerBookingLimits))
        {
            await migration.UpAsync(context.Database, default);
        }
        var now = DateTime.UtcNow;
        var start = now.Date.AddDays(3).AddHours(4);
        const string email = "customer@example.test";
        var accountId = Guid.NewGuid().ToString("N");
        var guestScope = "guest:" + new string('a', 64);

        ReservationRecord Request(string owner, DateTime at, string bay = "bay-2") => new()
        {
            AccountId = owner,
            Email = email,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            SubmissionHash = "booking-limit-test",
            Reference = "HIH-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
            StartUtc = at,
            EndUtc = at.AddHours(1),
            CreatedUtc = now,
            ReviewDeadlineUtc = now.AddMinutes(30),
            Service = "Regular",
            ResourceIds = [bay],
            Attendees = 1
        };

        var first = Request(guestScope, start);
        first.Email = "Customer@example.test";
        var legacyStore = new ReservationPersistence(context);
        await legacyStore.InsertAsync(first, default);
        var records = context.Database.GetCollection<ReservationRecord>("reservations");
        await records.UpdateOneAsync(x => x.Id == first.Id,
            Builders<ReservationRecord>.Update.Set(x => x.EmailVerificationId, new string('b', 64)));
        await new Migration_039_CustomerBookingLimits().UpAsync(context.Database, default);

        var store = new ReservationPersistence(context, Options.Create(new CustomerBookingLimits { Enabled = true }));
        var overlap = await Assert.ThrowsAsync<AllocationConflictException>(() =>
            store.InsertAsync(Request(accountId, start.AddMinutes(30), "bay-3"), default, verifiedEmail: email));
        Assert.Contains("overlaps", overlap.Message);
        Assert.True(overlap.CustomerBookingLimit);

        var adjacent = Request(accountId, start.AddHours(1));
        adjacent.Status = "Confirmed";
        await store.InsertAsync(adjacent, default, verifiedEmail: email);
        async Task<ReservationRecord?> TryAddAsync(ReservationRecord request)
        {
            try { return await store.InsertAsync(request, default, verifiedEmail: email); }
            catch (AllocationConflictException error) when (error.CustomerBookingLimit)
            {
                Assert.Contains("3 active reservations", error.Message);
                return null;
            }
        }

        var results = await Task.WhenAll(TryAddAsync(Request(accountId, start.AddDays(1))),
            TryAddAsync(Request(guestScope, start.AddDays(2))));
        Assert.Single(results, booking => booking is not null);
        Assert.Equal(first.Id, (await store.InsertAsync(first, default, verifiedEmail: email)).Id);

        await records.UpdateOneAsync(x => x.Id == first.Id,
            Builders<ReservationRecord>.Update.Set(x => x.ReviewDeadlineUtc, now.AddMinutes(-1)));
        var afterExpiry = Request(guestScope, start.AddDays(3));
        afterExpiry.DepositDeadlineUtc = now.AddMinutes(15);
        afterExpiry.PaymentStatus = "AwaitingDeposit";
        Assert.NotNull(await TryAddAsync(afterExpiry));
        Assert.Null(await TryAddAsync(Request(accountId, start.AddDays(4))));
        var approval = await Assert.ThrowsAsync<AllocationConflictException>(() =>
            store.TransitionAsync(first.Id, "approve", "Staff", now, [], default));
        Assert.True(approval.CustomerBookingLimit);

        await records.UpdateOneAsync(x => x.Id == adjacent.Id,
            Builders<ReservationRecord>.Update.Set(x => x.Status, "Cancelled"));
        Assert.NotNull(await TryAddAsync(Request(accountId, start.AddDays(5))));
    }
}
