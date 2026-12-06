using HoleInHub.Data.Context;
using HoleInHub.Data.Services;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
namespace HoleInHub.Data.Reservations;

public sealed partial class ReservationPersistence(IMongoDbContext context, IOptions<CustomerBookingLimits>? bookingLimits = null)
{
    public const int LifecycleBatchSize = 50;
    public Task<bool> ExistsAsync(string id, CancellationToken ct) => Reservations.Find(x => x.Id == id).AnyAsync(ct);

    private IMongoCollection<ReservationRecord> Reservations => context.Database.GetCollection<ReservationRecord>("reservations");
    private IMongoCollection<ResourceRecord> Resources => context.Database.GetCollection<ResourceRecord>("resources");
    public async Task<IReadOnlyList<ResourceRecord>> CatalogAsync(CancellationToken ct) => await Resources.Find(x => x.Active).SortBy(x => x.Id).ToListAsync(ct);
    public Task<List<ResourceRecord>> ReadResourceDirectoryAsync(CancellationToken ct) =>
        Resources.Find(_ => true).SortBy(x => x.Service).ThenBy(x => x.Name).ThenBy(x => x.Id).ToListAsync(ct);
    public Task<ReservationRecord?> OwnedAsync(string accountId, string id, CancellationToken ct) => Reservations.Find(x => x.Id == id && x.AccountId == accountId).FirstOrDefaultAsync(ct)!;
    public Task<ReservationRecord?> LatestOwnedAsync(string accountId, CancellationToken ct) => Reservations.Find(x => x.AccountId == accountId).SortByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct)!;
    public Task<ReservationRecord?> ByKeyAsync(string accountId, string key, CancellationToken ct) => Reservations.Find(x => x.AccountId == accountId && x.IdempotencyKey == key).FirstOrDefaultAsync(ct)!;
    private static FilterDefinition<ReservationRecord> HoldingCapacity(DateTime now)
    {
        var filter = Builders<ReservationRecord>.Filter;
        var rental = filter.Eq(x => x.Service, "WholeShop");
        var legacyRental = rental & !filter.Gte(x => x.PolicyVersion, 1);
        var collecting = filter.Where(x => x.DepositDeadlineUtc != null && x.PaymentStatus == "AwaitingDeposit");
        var liveHold = (collecting & filter.Gt(x => x.DepositDeadlineUtc, now))
            | (filter.Not(collecting) & filter.Gt(x => x.ReviewDeadlineUtc, now) & (rental | filter.Gt(x => x.StartUtc, now)));
        return filter.In(x => x.Status, ["Confirmed", "Checked-In"]) |
            (filter.Eq(x => x.Status, "Pending") & (liveHold | legacyRental));
    }

    public async Task<string[]> OccupiedAsync(DateTime start, DateTime end, CancellationToken ct, DateTime? now = null,
        string? exceptReservationId = null)
    {
        var filter = HoldingCapacity(now ?? DateTime.UtcNow) & Builders<ReservationRecord>.Filter.Where(x => x.ClassSessionId == null && x.StartUtc < end && x.EndUtc > start);
        if (exceptReservationId is not null) { filter &= Builders<ReservationRecord>.Filter.Ne(x => x.Id, exceptReservationId); }
        var records = await Reservations.Find(filter).Project(x => x.ResourceIds).ToListAsync(ct);
        var blocks = await Blocks.Find(x => x.ReleasedUtc == null && x.StartUtc < end && x.EndUtc > start).ToListAsync(ct);
        var classes = await Classes.Find(ClassAllocations(start, end)).Project(x => x.ResourceIds).ToListAsync(ct);
        var catalog = await CatalogAsync(ct);
        return records.Concat(classes).SelectMany(ids => ids).Concat(blocks.SelectMany(x => x.ResourceIds.Length == 0 ? catalog.Select(r => r.Id) : x.ResourceIds)).Distinct().ToArray();
    }
    private async Task GuardAsync(IClientSessionHandle session, ReservationRecord record, CancellationToken ct)
    {
        var guards = context.Database.GetCollection<BsonDocument>("allocation_guards"); var day = TimeZoneInfo.ConvertTimeFromUtc(record.StartUtc, TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila")).ToString("yyyy-MM-dd"); foreach (var id in new[] { "catalog" }.Concat(record.ResourceIds.Order().Select(x => $"{x}:{day}")))
        {
            await guards.UpdateOneAsync(session, new BsonDocument("_id", id), new BsonDocument("$inc", new BsonDocument("version", 1)), new UpdateOptions { IsUpsert = true }, ct);
        }
    }

    private Task GuardCatalogAsync(IClientSessionHandle session, CancellationToken ct) =>
        context.Database.GetCollection<BsonDocument>("allocation_guards").UpdateOneAsync(session, new BsonDocument("_id", "catalog"),
            new BsonDocument("$inc", new BsonDocument("version", 1)), new UpdateOptions { IsUpsert = true }, ct);

    private Task<ServiceCatalogRecord?> ReadAllocationServiceAsync(
        IClientSessionHandle? session, ReservationRecord booking, CancellationToken ct)
    {
        var catalog = context.Database.GetCollection<ServiceCatalogRecord>("service_catalog");
        var filter = Builders<ServiceCatalogRecord>.Filter.Where(item => item.Id == (booking.ServiceEntryId ?? booking.Service)
            && item.BookingService == booking.Service && !item.Deleted);
        return (session is null ? catalog.Find(filter) : catalog.Find(session, filter)).FirstOrDefaultAsync(ct)!;
    }
    public async Task<ReservationRecord> InsertAsync(ReservationRecord record, CancellationToken ct, string? encryptedReceipt = null,
        string? customerProfileId = null, Action<ReservationRecord, IReadOnlyList<ResourceRecord>>? validateCapacity = null,
        Func<ResourceRecord, bool>? automaticBay = null, bool requireCoach = false, string? verifiedEmail = null)
    {
        var requestedCoach = record.CoachId;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(15)); ct = timeout.Token;
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(async (s, token) =>
            {
                if (automaticBay is null) { await GuardAsync(s, record, token); }
                else { await GuardCatalogAsync(s, token); }
                var prior = await Reservations.Find(s, x => x.AccountId == record.AccountId && x.IdempotencyKey == record.IdempotencyKey).FirstOrDefaultAsync(token); if (prior != null)
                {
                    if ((record.ClassSessionId != null || prior.ClassSessionId != null) && prior.SubmissionHash != record.SubmissionHash)
                    { throw new AllocationConflictException("This submission was already received with different details."); }
                    return prior;
                }

                var now = record.CreatedUtc == default ? DateTime.UtcNow : record.CreatedUtc;
                record.BookingCustomerKey = record.ClassSessionId is not null || record.PackageId is not null
                    ? null
                    : !string.IsNullOrWhiteSpace(verifiedEmail) ? CustomerBookingLimits.KeyFor(verifiedEmail)
                    : customerProfileId is not null
                        ? await new HoleInHub.Data.Customers.CustomerProfilePersistence(context)
                            .ReadVerifiedBookingKeyAsync(s, customerProfileId, token)
                        : null;
                await EnsureCustomerBookingLimitsAsync(s, record, now, token, addingHold: true);

                var offering = await ReadAllocationServiceAsync(s, record, token);
                if (record.ServiceEntryId is not null && record.ServiceRevision is { } serviceRevision)
                {
                    if (offering is null || offering.Revision != serviceRevision || !offering.Active)
                    { throw new AllocationConflictException("The service changed. Review its availability and price before submitting again."); }
                }
                var catalog = await Resources.Find(s, x => x.Active).ToListAsync(token);
                if (record.Service != "WholeShop")
                {
                    var bayType = record.Service == "VIP" ? "VIP" : "Regular";
                    catalog = catalog.Where(bay => offering?.AllowedBayIds?.Contains(bay.Id) ?? bay.Service == bayType).ToList();
                }
                if (automaticBay is not null)
                {
                    record.ResourceIds = [];
                    foreach (var bay in catalog.Where(automaticBay).OrderBy(x => x.MaxTotalGuests).ThenBy(x => x.Id, StringComparer.Ordinal))
                    {
                        record.ResourceIds = [bay.Id];
                        if (!await HasAllocationConflictAsync(record, s, token, now)) { break; }
                        record.ResourceIds = [];
                    }
                    if (record.ResourceIds.Length == 0) { throw new AllocationConflictException("No bay could be assigned for this session.", sessionUnavailable: true); }
                    await GuardAsync(s, record, token);
                }
                if (record.Service == "WholeShop")
                {
                    catalog = catalog.Where(bay => HoleInHub.Data.Services.SeasonalRental.Includes(record.ServiceEntryId, bay.Service)).ToList();
                    if (record.ServiceEntryId == HoleInHub.Data.Services.SeasonalRental.Vip && catalog.Count != 2)
                    { throw new AllocationConflictException("Both VIP bays are required.", sessionUnavailable: true); }
                    if (record.PolicyVersion >= 2 && !record.ResourceIds.Order().SequenceEqual(catalog.Select(x => x.Id).Order()))
                    {
                        throw new AllocationConflictException("The bay catalog changed. Reload and select the whole-shop session again.", sessionUnavailable: true);
                    }
                    record.ResourceIds = catalog.Select(x => x.Id).Order().ToArray();
                    await GuardAsync(s, record, token);
                }

                if (record.ResourceIds.Length == 0 || record.ResourceIds.Any(id => !catalog.Any(r => r.Id == id)))
                {
                    throw new AllocationConflictException("One or more selected bays are unavailable for this service.", sessionUnavailable: true);
                }

                if (record.PolicyVersion == 1 && !record.Participants.Select(x => x.ResourceId).Order().SequenceEqual(record.ResourceIds.Order()))
                {
                    throw new AllocationConflictException("The bay catalog changed. Reload the form and check participant counts for every selected bay.");
                }
                var selected = catalog.Where(x => record.ResourceIds.Contains(x.Id)).ToArray();
                validateCapacity?.Invoke(record, selected);
                record.ResourceNames = selected.ToDictionary(x => x.Id, x => x.Name);
                if (record.ClassSessionId is not null) { await ClaimSeatsAsync(s, record, now, token); }
                else if (await HasAllocationConflictAsync(record, s, token, now))
                {
                    throw new AllocationConflictException("These bays are no longer available. Please choose another time or bay.", sessionUnavailable: true);
                }

                if ((record.Service is "PhilippineCoach" or "KpgaPro") && (requireCoach || requestedCoach != null))
                { await ClaimCoachAsync(s, record, requestedCoach, now, token); }
                if (record.EmailVerificationId != null)
                {
                    var verified = await context.Database.GetCollection<GuestVerificationRecord>("guest_verifications").UpdateOneAsync(s,
                        x => x.Id == record.EmailVerificationId && x.Email == record.Email && x.VerifiedUtc != null && x.ExpiresUtc > record.CreatedUtc && x.ConsumedBySubmissionKey == null,
                        Builders<GuestVerificationRecord>.Update.Set(x => x.ConsumedBySubmissionKey, record.IdempotencyKey), cancellationToken: token);
                    if (verified.ModifiedCount != 1)
                    {
                        throw new AllocationConflictException("Verify your email again before submitting another booking.");
                    }
                }
                record.CustomerAccountId = record.AccountId.StartsWith("guest:", StringComparison.Ordinal)
                    || record.AccountId.StartsWith("staff:", StringComparison.Ordinal) ? null : record.AccountId;
                await Reservations.InsertOneAsync(s, record, cancellationToken: token);
                var profiles = new HoleInHub.Data.Customers.CustomerProfilePersistence(context);
                if (await profiles.InstalledAsync(token))
                {
                    await profiles.AttachAsync(s, record, customerProfileId, token);
                }
                else if (customerProfileId is not null)
                {
                    throw new HoleInHub.Data.Customers.CustomerProfileConflictException("Apply the customer-profile database update before selecting a profile.");
                }

                await NotifyAsync(s, record, "submitted", record.DepositDeadlineUtc.HasValue
                    ? "Deposit required" : "Reservation request received", token, encryptedReceipt);
                return record;
            }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey) { var existing = await ByKeyAsync(record.AccountId, record.IdempotencyKey, ct); if (existing != null) { return existing; } throw; }
    }
    private async Task<bool> HasAllocationConflictAsync(ReservationRecord record, IClientSessionHandle? session, CancellationToken ct, DateTime now)
    {
        var bookingFilter = Builders<ReservationRecord>.Filter;
        var overlapping = HoldingCapacity(now) & bookingFilter.Where(x => x.ClassSessionId == null && x.Id != record.Id &&
            x.StartUtc < record.EndUtc && x.EndUtc > record.StartUtc) & bookingFilter.AnyIn(x => x.ResourceIds, record.ResourceIds);
        var bookings = session is null ? Reservations.Find(overlapping) : Reservations.Find(session, overlapping);
        if (await bookings.AnyAsync(ct))
        {
            return true;
        }
        var classFilter = ClassAllocations(record.StartUtc, record.EndUtc) & Builders<ClassSessionRecord>.Filter.AnyIn(x => x.ResourceIds, record.ResourceIds);
        if (record.ClassSessionId is not null) { classFilter &= Builders<ClassSessionRecord>.Filter.Ne(x => x.ClassSessionId, record.ClassSessionId); }
        if (await (session is null ? Classes.Find(classFilter) : Classes.Find(session, classFilter)).AnyAsync(ct)) { return true; }
        var blocks = context.Database.GetCollection<ScheduleBlock>("schedule_blocks");
        var blockFilter = Builders<ScheduleBlock>.Filter;
        var blocked = blockFilter.Where(x => x.ReleasedUtc == null && x.StartUtc < record.EndUtc && x.EndUtc > record.StartUtc) &
            (blockFilter.Size(x => x.ResourceIds, 0) | blockFilter.AnyIn(x => x.ResourceIds, record.ResourceIds));
        return await (session is null ? blocks.Find(blocked) : blocks.Find(session, blocked)).AnyAsync(ct);
    }
    public async Task ExpireAsync(DateTime now, string[] staffEmails, CancellationToken ct)
    {
        var filters = Builders<ReservationRecord>.Filter;
        var collecting = filters.Where(x => x.DepositDeadlineUtc != null && x.PaymentStatus == "AwaitingDeposit");
        var eligible = filters.Eq(x => x.Status, "Pending") & ((collecting & filters.Lte(x => x.DepositDeadlineUtc, now))
            | (filters.Not(collecting) & filters.Where(x => x.PackageId != null && x.ReviewDeadlineUtc <= now
                || x.Service != "WholeShop" && x.StartUtc <= now
                || x.Service == "WholeShop" && x.PolicyVersion >= 1 && x.ReviewDeadlineUtc <= now)));
        var due = await Reservations.Find(eligible).SortBy(x => x.ReviewDeadlineUtc).ThenBy(x => x.Id)
            .Limit(LifecycleBatchSize).ToListAsync(ct);
        foreach (var record in due)
        {
            using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
            await session.WithTransactionAsync(async (s, token) =>
            {
                await GuardAsync(s, record, token);
                var update = Builders<ReservationRecord>.Update.Inc(x => x.Revision, 1).Set(x => x.Status, "Expired")
                    .Set(x => x.CancellationRequested, false)
                    .Push(x => x.History, new HistoryRecord
                    {
                        EventType = "ReservationExpired",
                        ReservationStatus = "Expired",
                        Status = "Expired",
                        AtUtc = now,
                        Actor = "System"
                    });
                if (record.ClassSessionId is not null)
                {
                    var current = await Reservations.Find(s, eligible & filters.Eq(x => x.Id, record.Id)).FirstOrDefaultAsync(token);
                    if (current is null) { return false; }
                    await CancelFamilySeatsAsync(s, current, token);
                    update = update.Set(x => x.Learners, current.Learners);
                    if (current.PackageSeats != null) { update = update.Set(x => x.PackageSeats, current.PackageSeats); }
                }
                var result = await Reservations.UpdateOneAsync(s, eligible & filters.Eq(x => x.Id, record.Id), update, cancellationToken: token);
                if (result.ModifiedCount == 0) { return false; }
                foreach (var recipient in staffEmails.Append(record.Email).Where(email => !string.IsNullOrWhiteSpace(email)).Distinct())
                {
                    await context.Database.GetCollection<OutboxRecord>("outbox").InsertOneAsync(s, new OutboxRecord
                    {
                        Id = $"{record.Id}:expired:{recipient}",
                        Recipient = recipient,
                        Subject = "Reservation request expired",
                        Body = $"Your request (Reservation ID: {record.Reference}) expired before confirmation. Its bay hold has been released.",
                        DueUtc = now,
                        ReservationId = record.Id,
                        RequiredStatus = "Expired"
                    }, cancellationToken: token);
                }
                return true;
            }, cancellationToken: ct);
        }
    }
    public Task<ResourceRecord?> GetResourceAsync(string id, CancellationToken ct) =>
        Resources.Find(x => x.Id == id).FirstOrDefaultAsync(ct)!;

    public async Task AddResourceAsync(ResourceRecord resource, CancellationToken ct, IReadOnlyList<ServiceImageRecord>? images = null)
    {
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        await session.WithTransactionAsync(async (s, token) =>
        {
            await GuardCatalogAsync(s, token);
            var now = DateTime.UtcNow;
            if (await Reservations.Find(s, x => x.Service == "WholeShop" &&
                (x.Status == "Checked-In" || ((x.Status == "Pending" || x.Status == "Confirmed") && x.EndUtc > now))).AnyAsync(token))
            { throw new AllocationConflictException("Resource catalog changes require resolving active whole-shop allocations first."); }
            await ServiceCatalogPersistence.StoreImagesAsync(context, s, images ?? [], token);
            try { await Resources.InsertOneAsync(s, resource, cancellationToken: token); }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            { throw new AllocationConflictException("A bay with that ID already exists."); }
            return true;
        }, cancellationToken: ct);
    }

    public async Task<bool> EditResourceAsync(ResourceRecord edited, long expectedRevision, DateTime now, CancellationToken ct,
        Action<ResourceRecord, ResourceRecord, IReadOnlyList<ResourceRecord>, IReadOnlyList<ReservationRecord>>? validateCapacityChange = null,
        IReadOnlyList<ServiceImageRecord>? images = null, bool? active = null)
    {
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        return await session.WithTransactionAsync(async (s, token) =>
        {
            await GuardCatalogAsync(s, token);
            var resource = await Resources.Find(s, x => x.Id == edited.Id).FirstOrDefaultAsync(token);
            if (resource is null) { return false; }
            if (resource.Revision != expectedRevision)
            { throw new AllocationConflictException("This bay was changed by someone else. Reload the inventory before editing."); }
            var filters = Builders<ReservationRecord>.Filter;
            var affected = filters.AnyEq(x => x.ResourceIds, edited.Id);
            var blocking = filters.Eq(x => x.Status, "Checked-In") | (HoldingCapacity(now) & filters.Gt(x => x.EndUtc, now));
            if (active.HasValue && resource.Active != active.Value)
            {
                var availabilityAffected = filters.Eq(x => x.Service, "WholeShop");
                if (!active.Value) { availabilityAffected |= affected; }
                if (await Reservations.Find(s, availabilityAffected & blocking).AnyAsync(token))
                { throw new AllocationConflictException("Resolve current or upcoming reservations on this bay and any whole-shop bookings before changing availability."); }
            }
            if (resource.Service != edited.Service)
            {
                if (await Reservations.Find(s, (affected | filters.Eq(x => x.Service, "WholeShop")) & blocking).AnyAsync(token))
                { throw new AllocationConflictException("Resolve current or upcoming reservations on this bay and whole-shop bookings before changing its type."); }
            }
            if (validateCapacityChange is not null && (resource.MaxPlayers != edited.MaxPlayers ||
                resource.MaxTotalGuests != edited.MaxTotalGuests || resource.MaxNonPlayers != edited.MaxNonPlayers))
            {
                var upcoming = await Reservations.Find(s, affected & blocking & filters.Gt(x => x.EndUtc, now)).ToListAsync(token);
                if (upcoming.Count > 0)
                {
                    var catalog = await Resources.Find(s, _ => true).ToListAsync(token);
                    validateCapacityChange(resource, edited, catalog, upcoming);
                }
            }
            var update = Builders<ResourceRecord>.Update.Set(x => x.Name, edited.Name).Set(x => x.Service, edited.Service)
                .Set(x => x.MaxPlayers, edited.MaxPlayers).Set(x => x.MaxTotalGuests, edited.MaxTotalGuests)
                .Set(x => x.MaxNonPlayers, edited.MaxNonPlayers).Inc(x => x.Revision, 1);
            if (active.HasValue) { update = update.Set(x => x.Active, active.Value); }
            if (edited.Images is not null)
            {
                update = update.Set(x => x.Images, edited.Images).Set(x => x.Location, edited.Location).Set(x => x.Description, edited.Description);
                if (edited.BookingClips is not null)
                { update = update.Set(x => x.BookingClips, edited.BookingClips).Set(x => x.BookingCoverClip, edited.BookingCoverClip); }
                await ServiceCatalogPersistence.StoreImagesAsync(context, s, images ?? [], token);
            }
            await Resources.UpdateOneAsync(s, x => x.Id == edited.Id, update, cancellationToken: token);
            return true;
        }, cancellationToken: ct);
    }

    public async Task<bool> SetResourceActiveAsync(string id, bool active, DateTime now, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var session = await context.Client.StartSessionAsync(cancellationToken: timeout.Token);
        return await session.WithTransactionAsync(async (s, token) =>
        {
            await GuardCatalogAsync(s, token);
            var resource = await Resources.Find(s, x => x.Id == id).FirstOrDefaultAsync(token);
            if (resource is null) { return false; }
            if (resource.Active == active) { return true; }
            var filters = Builders<ReservationRecord>.Filter;
            var affected = filters.Eq(x => x.Service, "WholeShop");
            if (!active) { affected |= filters.AnyEq(x => x.ResourceIds, id); }
            var blocking = filters.Eq(x => x.Status, "Checked-In") |
                (HoldingCapacity(now) & filters.Gt(x => x.EndUtc, now));
            var conflicts = await Reservations.Find(s, affected & blocking).AnyAsync(token);
            if (conflicts)
            {
                throw new AllocationConflictException("Resolve current or upcoming reservations on this bay and any whole-shop bookings before changing availability.");
            }
            await Resources.UpdateOneAsync(s, x => x.Id == id, Builders<ResourceRecord>.Update.Set(x => x.Active, active), cancellationToken: token);
            return true;
        }, cancellationToken: timeout.Token);
    }
    public async Task MarkOverdueAsync(DateTime now, string[] staffEmails, CancellationToken ct)
    {
        var filters = Builders<ReservationRecord>.Filter;
        const string marker = "Review overdue";
        var eligible = filters.Where(x => x.Status == "Pending" && x.Service != "WholeShop" && x.PackageId == null &&
            (x.DepositDeadlineUtc == null || x.PaymentStatus != "AwaitingDeposit") &&
            x.ReviewDeadlineUtc <= now && x.StartUtc > now) & filters.Not(filters.ElemMatch(x => x.History, entry => entry.Status == marker));
        var due = await Reservations.Find(eligible).SortBy(x => x.ReviewDeadlineUtc).ThenBy(x => x.Id)
            .Limit(LifecycleBatchSize).ToListAsync(ct);
        foreach (var record in due)
        {
            using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
            await session.WithTransactionAsync(async (transaction, token) =>
            {
                await GuardAsync(transaction, record, token);
                var change = Builders<ReservationRecord>.Update.Inc(x => x.Revision, 1)
                    .Push(x => x.History, new HistoryRecord
                    {
                        ReservationStatus = "Pending",
                        Status = marker,
                        AtUtc = now,
                        Actor = "System",
                        Reason = "The review deadline passed and the bay hold was released."
                    });
                var applied = await Reservations.UpdateOneAsync(transaction, eligible & filters.Eq(x => x.Id, record.Id), change, cancellationToken: token);
                if (applied.ModifiedCount == 0) { return false; }

                var messages = staffEmails.Append(record.Email).Where(email => !string.IsNullOrWhiteSpace(email)).Distinct()
                    .Select(recipient => new OutboxRecord
                    {
                        Id = $"{record.Id}:overdue:{recipient}",
                        Recipient = recipient,
                        Subject = $"Overdue review: {record.Reference}",
                        Body = $"Request (Reservation ID: {record.Reference}) is still awaiting staff review. Its bay hold has been released and confirmation depends on availability.",
                        DueUtc = now,
                        ReservationId = record.Id,
                        RequiredStatus = "Pending"
                    }).ToArray();
                if (messages.Length > 0)
                {
                    await context.Database.GetCollection<OutboxRecord>("outbox").InsertManyAsync(transaction, messages, cancellationToken: token);
                }
                return true;
            }, cancellationToken: ct);
        }
    }

}
public sealed class AllocationConflictException(string message, bool sessionUnavailable = false, bool customerBookingLimit = false) : Exception(message)
{
    public bool SessionUnavailable { get; } = sessionUnavailable;
    public bool CustomerBookingLimit { get; } = customerBookingLimit;
}





