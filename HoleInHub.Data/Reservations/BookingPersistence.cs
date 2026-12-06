using System.Text.RegularExpressions;
using HoleInHub.Data.Context;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed partial class ReservationPersistence
{
    public Task<ReservationRecord?> ByIdAsync(string id, CancellationToken ct) => Reservations.Find(x => x.Id == id).FirstOrDefaultAsync(ct)!;

    public Task<List<ReservationRecord>> NotificationBookingsAsync(string[] ids, CancellationToken ct) =>
        Reservations.Find(Builders<ReservationRecord>.Filter.In(x => x.Id, ids))
            .Project(x => new ReservationRecord
            {
                Id = x.Id,
                ReservationId = x.ReservationId,
                Status = x.Status,
                Service = x.Service,
                PaymentStatus = x.PaymentStatus,
                CancellationRequested = x.CancellationRequested,
                StartUtc = x.StartUtc
            }).ToListAsync(ct);
    public Task<ReservationRecord?> ByAccessAsync(string id, string hash, CancellationToken ct) => Reservations.Find(x => (id == "" || x.Id == id) && x.AccessTokenHash == hash).FirstOrDefaultAsync(ct)!;
    public async Task<IReadOnlyDictionary<string, long>> ReviewCountsAsync(DateTime now, CancellationToken ct)
    {
        var keys = new[] { "pending", "overdue", "changes", "cancellations", "deposit", "awaiting" };
        var counts = await Task.WhenAll(keys.Select(key =>
            Reservations.CountDocumentsAsync(ReviewSelection(key, now), cancellationToken: ct)));
        return keys.Select((key, index) => (key, count: counts[index])).ToDictionary(item => item.key, item => item.count);
    }

    public async Task<IReadOnlyList<ReservationRecord>> ReviewQueueAsync(string kind, DateTime now, DateTime? dayStart,
        bool bySession, CancellationToken ct, int page = 0)
    {
        var filters = Builders<ReservationRecord>.Filter;
        var selection = ReviewSelection(kind, now);
        if (dayStart is { } start)
        {
            selection &= filters.Gte(x => x.StartUtc, start) & filters.Lt(x => x.StartUtc, start.AddDays(1));
        }
        if (page > 0)
        {
            var pending = new BsonDocument("$eq", new BsonArray { "$Status", "Pending" });
            var depositDeadline = new BsonDocument("$cond", new BsonArray {
                new BsonDocument("$eq", new BsonArray { "$PaymentStatus", "AwaitingDeposit" }),
                new BsonDocument("$ifNull", new BsonArray { "$DepositDeadlineUtc", "$ReviewDeadlineUtc" }), "$ReviewDeadlineUtc"
            });
            BsonValue deadline = kind == "cancelled" ? new BsonString("$StartUtc")
                : new BsonDocument("$cond", new BsonArray { pending, depositDeadline, new BsonDateTime(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc)) });
            var sort = bySession
                ? new BsonDocument { { "_queueOverdue", -1 }, { "StartUtc", 1 }, { "_id", 1 } }
                : new BsonDocument { { "_queueDeadline", kind == "cancelled" ? -1 : 1 }, { "StartUtc", 1 }, { "_id", 1 } };
            var stages = new BsonDocument[]
            {
                new("$match", selection.Render(new(Reservations.DocumentSerializer, BsonSerializer.SerializerRegistry))),
                new("$set", new BsonDocument {
                    { "_queueDeadline", deadline },
                    { "_queueOverdue", new BsonDocument("$and", new BsonArray { pending, new BsonDocument("$lte", new BsonArray { depositDeadline, now }) }) }
                }),
                new("$sort", sort),
                new("$skip", (Math.Clamp(page, 1, 1000) - 1) * 20),
                new("$limit", 21),
                new("$unset", new BsonArray { "_queueDeadline", "_queueOverdue" })
            };
            return await Reservations.Aggregate<ReservationRecord>(stages).ToListAsync(ct);
        }
        var query = Reservations.Find(selection);
        var ordered = bySession ? query.SortBy(x => x.StartUtc) : query.SortBy(x => x.ReviewDeadlineUtc);
        return await ordered.ThenBy(x => x.Id).Limit(200).ToListAsync(ct);
    }

    private static FilterDefinition<ReservationRecord> ReviewSelection(string kind, DateTime now)
    {
        var filters = Builders<ReservationRecord>.Filter;
        var pending = filters.Eq(x => x.Status, "Pending");
        var cancellation = filters.Eq(x => x.CancellationRequested, true);
        var changes = filters.Where(x => x.ScheduleChange != null && x.ScheduleChange.Status == "Pending");
        var collecting = filters.Where(x => x.DepositDeadlineUtc != null && x.PaymentStatus == "AwaitingDeposit");
        var deposit = (pending & collecting) | filters.Where(x => x.PaymentStatus == "LatePayment" || x.Service == "WholeShop" && x.Status == "Pending"
            || x.DepositDeadlineUtc != null && x.PaymentStatus == "DepositReceived"
                && (x.Status == "Expired" || x.Status == "Cancelled" || x.Status == "Rejected"));
        var ordinary = pending & filters.Ne(x => x.Service, "WholeShop");
        return kind switch
        {
            "overdue" => ordinary & filters.Not(collecting) & filters.Lte(x => x.ReviewDeadlineUtc, now),
            "pending" => ordinary & filters.Gt(x => x.ReviewDeadlineUtc, now) & filters.Not(cancellation) & filters.Not(changes) & filters.Not(deposit),
            "cancellations" => cancellation,
            "cancelled" => filters.Eq(x => x.Status, "Cancelled"),
            "all-cancellations" => cancellation | filters.Eq(x => x.Status, "Cancelled"),
            "changes" => changes & filters.Not(cancellation),
            "deposit" => deposit & filters.Not(cancellation) & filters.Not(changes),
            "awaiting" => (pending | changes | deposit) & filters.Not(cancellation),
            _ => pending | cancellation | changes | deposit
        };
    }

    public async Task<IReadOnlyList<ReservationRecord>> ExpiredRequestsAsync(DateTime? startUtc, DateTime? endUtc, CancellationToken ct, int page = 0, bool bySession = false)
    {
        var filters = Builders<ReservationRecord>.Filter;
        var filter = filters.Eq(x => x.Status, "Expired");
        if (startUtc is { } start)
        {
            var end = endUtc ?? throw new ArgumentException("A session date requires both interval endpoints.", nameof(endUtc));
            filter &= filters.Gte(x => x.StartUtc, start) & filters.Lt(x => x.StartUtc, end);
        }
        var query = Reservations.Find(filter);
        var ordered = bySession ? query.SortBy(x => x.StartUtc) : query.SortByDescending(x => x.ReviewDeadlineUtc);
        var stable = bySession ? ordered.ThenBy(x => x.Id) : ordered.ThenByDescending(x => x.Id);
        return await stable
            .Skip(page > 0 ? (Math.Clamp(page, 1, 1000) - 1) * 20 : 0).Limit(page > 0 ? 21 : 200).ToListAsync(ct);
    }

    public Task<long> PendingReviewCountAsync(DateTime now, CancellationToken ct) =>
        Reservations.CountDocumentsAsync(x => x.Status == "Pending" && !x.CancellationRequested && x.Service != "WholeShop" && x.StartUtc > now
            && (x.DepositDeadlineUtc == null || x.PaymentStatus != "AwaitingDeposit"), cancellationToken: ct);

    public async Task<(long Past, long Cancellations)?> ReadCustomerContextAsync(ReservationRecord booking, DateTime now, CancellationToken ct)
    {
        var filter = Builders<ReservationRecord>.Filter;
        var identity = booking.AccountId.StartsWith("guest:", StringComparison.Ordinal) && !string.IsNullOrEmpty(booking.EmailVerificationId)
            ? GuestEmail(booking.Email)
            : !string.IsNullOrEmpty(booking.CustomerAccountId)
                ? filter.Eq(x => x.CustomerAccountId, booking.CustomerAccountId)
                : null;
        if (identity is null)
        {
            return null;
        }
        var other = identity & filter.Ne(x => x.Id, booking.Id);
        var options = new CountOptions { Collation = GuestEmailCollation };
        var past = await Reservations.CountDocumentsAsync(other & filter.Lte(x => x.EndUtc, now) &
            filter.In(x => x.Status, new[] { "Confirmed", "Checked-In", "Completed", "No-show" }), options, ct);
        var cancellations = await Reservations.CountDocumentsAsync(other & filter.Eq(x => x.Status, "Cancelled"), options, ct);
        return (past, cancellations);
    }

    public async Task<bool> HasReviewConflictAsync(ReservationRecord record, CancellationToken ct, IClientSessionHandle? session = null, DateTime? now = null)
    {
        if (record.Status == "Pending" && record.Service != "WholeShop" && record.ClassSessionId is null
            && record.ReviewDeadlineUtc <= (now ?? DateTime.UtcNow))
        {
            var service = await ReadAllocationServiceAsync(session, record, ct);
            if (service?.AllowedBayIds is { } allowed
                && record.ResourceIds.Any(id => !allowed.Contains(id))) { return true; }
        }
        var resources = Builders<ResourceRecord>.Filter.Where(x => x.Active) & Builders<ResourceRecord>.Filter.In(x => x.Id, record.ResourceIds);
        var active = session is null ? Resources.Find(resources) : Resources.Find(session, resources);
        return record.ResourceIds.Length == 0 || await active.CountDocumentsAsync(ct) != record.ResourceIds.Length ||
            await HasAllocationConflictAsync(record, session, ct, now ?? DateTime.UtcNow);
    }

    public Task<string?> FindIdByReferenceAsync(string reference, CancellationToken ct) =>
        Reservations.Find(x => x.ReservationId == reference).Project(x => x.Id).FirstOrDefaultAsync(ct)!;

    public Task<List<ReservationRecord>> SearchStaffBookingsAsync(string term, CancellationToken ct)
    {
        return Reservations.Find(StaffBookingSearchFilter(term))
            .SortByDescending(x => x.StartUtc).Limit(10)
            .Project(x => new ReservationRecord
            {
                Id = x.Id,
                Reference = x.Reference,
                FirstName = x.FirstName,
                LastName = x.LastName,
                StartUtc = x.StartUtc,
                EndUtc = x.EndUtc,
                Service = x.Service,
                Status = x.Status,
                ResourceIds = x.ResourceIds,
                ResourceNames = x.ResourceNames,
                Attendees = x.Attendees
            }).ToListAsync(ct);
    }

    private static FilterDefinition<ReservationRecord> StaffBookingSearchFilter(string term)
    {
        var exact = Builders<ReservationRecord>.Filter.In(x => x.ReservationId, [term, term.ToUpperInvariant()]);
        if (term.StartsWith("HIH-", StringComparison.OrdinalIgnoreCase)) { return exact; }
        var names = new BsonDocument("$expr", new BsonDocument("$regexMatch", new BsonDocument
        {
            { "input", new BsonDocument("$concat", new BsonArray
                {
                    new BsonDocument("$ifNull", new BsonArray { "$FirstName", "" }),
                    " ",
                    new BsonDocument("$ifNull", new BsonArray { "$LastName", "" })
                }) },
            { "regex", Regex.Escape(term) },
            { "options", "i" }
        }));
        return exact | names;
    }

    public async Task<(List<ResourceRecord> Resources, List<ReservationRecord> Bookings, List<ScheduleBlock> Blocks)>
        ReadScheduleAsync(DateTime startUtc, DateTime endUtc, CancellationToken ct, DateTime now)
    {
        var resources = Resources.Find(_ => true).SortBy(x => x.Id).ToListAsync(ct);
        var filters = Builders<ReservationRecord>.Filter;
        var bookings = Reservations.Find(filters.Where(x => x.StartUtc < endUtc && x.EndUtc > startUtc) &
            (HoldingCapacity(now) | filters.In(x => x.Status, new[] { "Completed", "No-show", "Cancelled" })))
            .SortBy(x => x.StartUtc).ToListAsync(ct);
        var blocks = context.Database.GetCollection<ScheduleBlock>("schedule_blocks")
            .Find(x => x.ReleasedUtc == null && x.StartUtc < endUtc && x.EndUtc > startUtc).ToListAsync(ct);
        await Task.WhenAll(resources, bookings, blocks);
        return (await resources, await bookings, await blocks);
    }

    private Task NotifyAsync(IClientSessionHandle session, ReservationRecord record, string eventName, string subject, CancellationToken ct, string? encryptedBody = null) =>
        string.IsNullOrEmpty(record.Email) ? Task.CompletedTask : context.Database.GetCollection<OutboxRecord>("outbox").InsertOneAsync(session, new OutboxRecord
        {
            Id = $"{record.Id}:{eventName}",
            Recipient = record.Email,
            Subject = eventName == "submitted" ? $"{subject} (Reservation ID: {record.Reference})" : subject,
            Body = encryptedBody ?? $"Reservation ID: {record.Reference}. Status: {record.Status}. Session {record.StartUtc:O}. Review/payment deadline {record.ReviewDeadlineUtc:O}. Keep your booking status link to view updates.",
            ReservationId = record.Id,
            RequiredStatus = eventName == "submitted" ? null : record.Status,
            DueUtc = DateTime.UtcNow
        }, cancellationToken: ct);

    public async Task<bool> TransitionAsync(string id, string action, string actor, DateTime now, string[] staffEmails, CancellationToken ct,
        string reason = "", long? expectedRevision = null, string? rebookUrl = null,
        Func<ReservationRecord, IReadOnlyList<ResourceRecord>, ParticipantRecord[]>? confirmParticipants = null, bool requireCoach = false)
    {
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        return await session.WithTransactionAsync(async (s, token) =>
        {
            var record = await Reservations.Find(s, x => x.Id == id).FirstOrDefaultAsync(token);
            if (record == null)
            {
                return false;
            }

            await GuardAsync(s, record, token);
            if (expectedRevision.HasValue && record.Revision != expectedRevision.Value) { return false; }
            // The guard makes expiry, payment, approval and cancellation compete on the same allocation.
            var update = Builders<ReservationRecord>.Update;
            var pending = record.Status == "Pending" && (record.Service == "WholeShop" || record.PackageId != null
                ? record.ReviewDeadlineUtc > now : record.StartUtc > now);
            var selfService = action == "request-cancellation" && record.Service != "WholeShop";
            UpdateDefinition<ReservationRecord> change;
            string history;
            switch (action)
            {
                case "approve" when pending && record.Service != "WholeShop" && !record.CancellationRequested
                    && (record.DepositDeadlineUtc == null || record.PaymentStatus == "DepositReceived")
                    && (!(record.Service is "PhilippineCoach" or "KpgaPro" or "KpgaGroup") || record.CoachConfirmed):
                    if (record.ReviewDeadlineUtc <= now)
                    {
                        await EnsureCustomerBookingLimitsAsync(s, record, now, token, addingHold: true);
                    }
                    if (await HasReviewConflictAsync(record, token, s, now))
                    {
                        throw new AllocationConflictException("The bay is no longer available for this session. Check the schedule before approving.");
                    }
                    if ((record.Service is "PhilippineCoach" or "KpgaPro") && (requireCoach || record.CoachId != null))
                    {
                        if (record.CoachId == null) { throw new AllocationConflictException("Assign a coach before approving this lesson."); }
                        await ClaimCoachAsync(s, record, record.CoachId, now, token);
                    }
                    record.Status = "Confirmed";
                    history = "Confirmed";
                    change = update.Set(x => x.Status, record.Status);
                    if (record.PackageId == null && confirmParticipants is not null && record.Participants.Length == 0)
                    {
                        var bays = await Resources.Find(s, Builders<ResourceRecord>.Filter.Eq(x => x.Active, true) &
                            Builders<ResourceRecord>.Filter.In(x => x.Id, record.ResourceIds)).ToListAsync(token);
                        record.Participants = confirmParticipants(record, bays);
                        change = change.Set(x => x.Participants, record.Participants);
                    }
                    break;
                case "reschedule" when pending && record.Service != "WholeShop" && !record.CancellationRequested
                    && (record.DepositDeadlineUtc == null || record.PaymentStatus == "DepositReceived")
                    && record.ReviewDeadlineUtc <= now && !string.IsNullOrWhiteSpace(record.Email) && rebookUrl is not null:
                    if (!await HasReviewConflictAsync(record, token, s, now)) { return false; }
                    record.Status = "Rejected"; history = "Reschedule requested";
                    reason = "Original slot no longer available.";
                    change = update.Set(x => x.Status, record.Status); break;
                case "reject" when pending:
                    record.Status = "Rejected"; history = "Rejected"; change = update.Set(x => x.Status, record.Status).Set(x => x.CancellationRequested, false); break;
                case "coach" when pending && (record.DepositDeadlineUtc == null || record.PaymentStatus == "DepositReceived")
                    && record.Service is "PhilippineCoach" or "KpgaPro" or "KpgaGroup":
                    if (requireCoach && (record.Service is "PhilippineCoach" or "KpgaPro") && record.CoachId == null) { return false; }
                    if (record.CoachConfirmed)
                    {
                        return true;
                    }

                    history = "Coach confirmed"; change = update.Set(x => x.CoachConfirmed, true); break;
                case "request-cancellation" when selfService && record.Status == "Cancelled":
                    return true;
                case "request-cancellation" when selfService && (record.Status is "Pending" or "Confirmed") && record.StartUtc >= now.AddHours(1):
                    record.Status = "Cancelled"; history = "Cancelled";
                    change = update.Set(x => x.Status, record.Status).Set(x => x.CancellationRequested, false);
                    if (record.ScheduleChange?.Status == "Pending")
                    {
                        change = change.Set(x => x.ScheduleChange!.Status, "Declined").Set(x => x.ScheduleChange!.DecidedUtc, now);
                    }
                    break;
                case "request-cancellation" when !selfService && (record.Status is "Pending" or "Confirmed") && record.StartUtc >= now.AddHours(1):
                    if (record.CancellationRequested)
                    {
                        return true;
                    }

                    history = "Cancellation requested"; change = update.Set(x => x.CancellationRequested, true); break;
                case "staff-cancel" when (record.Status is "Pending" or "Confirmed") && record.StartUtc > now && record.StartUtc < now.AddHours(1):
                case "cancel" when record.CancellationRequested && record.Status is "Pending" or "Confirmed":
                    record.Status = "Cancelled"; history = "Cancelled"; change = update.Set(x => x.Status, record.Status).Set(x => x.CancellationRequested, false); break;
                case "keep" when record.CancellationRequested && record.Status is "Pending" or "Confirmed":
                    history = "Cancellation declined"; change = update.Set(x => x.CancellationRequested, false); break;
                default: return false;
            }
            if (record.ClassSessionId != null && record.Status is "Rejected" or "Cancelled")
            {
                await CancelFamilySeatsAsync(s, record, token);
                change = change.Set(x => x.Learners, record.Learners);
                if (record.PackageSeats != null) { change = change.Set(x => x.PackageSeats, record.PackageSeats); }
            }
            var eventType = action switch
            {
                "approve" => "ReservationConfirmed",
                "reject" or "reschedule" => "ReservationRejected",
                "coach" => "CoachConfirmed",
                "request-cancellation" => selfService ? "ReservationCancelled" : "CancellationRequested",
                "cancel" or "staff-cancel" => "ReservationCancelled",
                "keep" => "CancellationDeclined",
                _ => throw new InvalidOperationException("Unsupported reservation action.")
            };
            if (eventType == "ReservationCancelled")
            {
                if (record.DemoDepositCheckout || !record.HasDemoDeposit())
                {
                    change = change.Set(x => x.PosCancellation, new PosCancellation(now, now));
                }
                if (!selfService && record.ScheduleChange?.Status == "Pending")
                {
                    change = change.Set(x => x.ScheduleChange!.Status, "Declined").Set(x => x.ScheduleChange!.DecidedUtc, now);
                }
            }
            change = change.Push(x => x.History, new HistoryRecord { EventType = eventType, ReservationStatus = record.Status, Status = history, Actor = actor, AtUtc = now, Reason = reason });
            await Reservations.UpdateOneAsync(s, x => x.Id == id, change.Inc(x => x.Revision, 1), cancellationToken: token);
            var message = action == "reschedule"
                ? $"The original slot for your booking (Reservation ID: {record.Reference}) is no longer available. Choose another time: {rebookUrl}"
                : selfService ? $"You cancelled your booking (Reservation ID: {record.Reference}). Any remaining bay hold has been released." : null;
            if (action == "approve" && record.PackageDates is { Length: > 0 } lessons && !string.IsNullOrWhiteSpace(record.Email))
            {
                message = $"Your lesson registration {record.Reference} is confirmed. Your seats are guaranteed for these classes (Manila time): " +
                    string.Join(", ", lessons.Select(d => d.StartUtc.AddHours(8).ToString("ddd, dd MMM yyyy h:mm tt"))) + ".";
                foreach (var lesson in lessons.Where(d => d.StartUtc > now))
                {
                    var due = lesson.StartUtc.AddHours(-24);
                    await context.Database.GetCollection<OutboxRecord>("outbox").InsertOneAsync(s, new OutboxRecord
                    {
                        Id = $"{id}:lesson:{lesson.ClassSessionId}",
                        ProgramLessonId = lesson.ClassSessionId,
                        ReservationId = id,
                        Recipient = record.Email,
                        DueUtc = due < now ? now : due,
                        ExpiresUtc = lesson.StartUtc,
                        Subject = "Your upcoming KPGA lesson",
                        Body = $"Your confirmed lesson is on {lesson.StartUtc.AddHours(8):ddd, dd MMM yyyy} at {lesson.StartUtc.AddHours(8):h:mm tt} Manila time. Your seats are reserved under {record.Reference}."
                    }, cancellationToken: token);
                }
            }
            await NotifyAsync(s, record, $"action:{record.History.Count}:{action}", history, token, message);
            if (action == "request-cancellation")
            {
                foreach (var email in staffEmails.Distinct())
                {
                    await context.Database.GetCollection<OutboxRecord>("outbox").InsertOneAsync(s, new OutboxRecord
                    {
                        Id = $"{id}:cancel:{record.History.Count}:{email}",
                        Recipient = email,
                        Subject = selfService ? "Reservation cancelled" : "Cancellation review needed",
                        Body = selfService ? $"The customer cancelled {record.Reference}."
                            : $"Review cancellation for {record.Reference}. Its allocation remains held.",
                        DueUtc = now,
                        ReservationId = id,
                        RequiredStatus = selfService ? "Cancelled" : null
                    }, cancellationToken: token);
                }
            }
            return true;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
    }

    public async Task<bool> ApplyDemoPaymentAsync(string id, string outcome, string reference, DateTime now, CancellationToken ct)
    {
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        return await session.WithTransactionAsync(async (s, token) =>
        {
            var record = await Reservations.Find(s, x => x.Id == id && x.Service == "WholeShop" && x.PolicyVersion >= 1).FirstOrDefaultAsync(token);
            if (record == null)
            {
                return false;
            }

            await GuardAsync(s, record, token);
            if (record.PaymentStatus == "DepositReceived")
            {
                return true;
            }

            if (record.PaymentStatus == "LatePayment")
            {
                return false;
            }

            var eligible = record.Status == "Pending" && record.ReviewDeadlineUtc > now;
            var paid = outcome == "success";
            if (paid && eligible && await HasAllocationConflictAsync(record, s, token, now)) { eligible = false; }
            var status = paid ? (eligible ? "DepositReceived" : "LatePayment") : outcome == "failure" ? "Failed" : "CheckoutCancelled";
            if (!eligible && !paid)
            {
                return false;
            }

            var change = Builders<ReservationRecord>.Update.Set(x => x.PaymentStatus, status);
            if (paid)
            {
                change = change.Set(x => x.PaymentReference, reference);
                if (eligible) { record.Status = "Confirmed"; change = change.Set(x => x.Status, "Confirmed"); }
                else if (record.Status == "Pending") { record.Status = "Expired"; change = change.Set(x => x.Status, "Expired"); }
            }
            change = change.Push(x => x.History, new HistoryRecord { EventType = "DemoPaymentRecorded", ReservationStatus = record.Status, Status = "Demo payment: " + status, AtUtc = now, Actor = "Demo POS" });
            await Reservations.UpdateOneAsync(s, x => x.Id == id, change.Inc(x => x.Revision, 1), cancellationToken: token);
            if (paid)
            {
                await NotifyAsync(s, record, status, eligible ? "Reservation confirmed — deposit recorded" : "Late payment requires reconciliation", token);
            }

            return eligible;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
    }
}

public sealed class EmailVerificationPersistence(IMongoDbContext context)
{
    private IMongoCollection<GuestVerificationRecord> Records => context.Database.GetCollection<GuestVerificationRecord>("guest_verifications");
    public async Task<bool> IssueAsync(GuestVerificationRecord record, OutboxRecord email, CancellationToken ct, EmailDeliveryQuota? quota = null)
    {
        email.ExpiresUtc = record.ExpiresUtc;
        email.VerificationId = record.Id;
        email.VerificationIssuedUtc = record.SentUtc;
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(async (s, token) =>
            {
                if (quota is not null)
                {
                    var limits = context.Database.GetCollection<RecoveryDeliveryRecord>("guest_recovery_quotas");
                    var guard = await limits.FindOneAndUpdateAsync(s, Builders<RecoveryDeliveryRecord>.Filter.Eq(x => x.Id, quota.Id),
                        Builders<RecoveryDeliveryRecord>.Update.Inc(x => x.Version, 1).SetOnInsert(x => x.IssuedUtc, []).SetOnInsert(x => x.ExpiresUtc, record.SentUtc + quota.Window),
                        new FindOneAndUpdateOptions<RecoveryDeliveryRecord> { IsUpsert = true, ReturnDocument = ReturnDocument.After }, token);
                    var recent = guard.IssuedUtc.Where(x => x > record.SentUtc - quota.Window).ToList();
                    if (recent.Count >= quota.Limit || recent.Any(x => x > record.SentUtc - quota.Cooldown)) { return false; }
                    recent.Add(record.SentUtc);
                    await limits.UpdateOneAsync(s, x => x.Id == quota.Id, Builders<RecoveryDeliveryRecord>.Update
                        .Set(x => x.IssuedUtc, recent).Set(x => x.ExpiresUtc, record.SentUtc + quota.Window), cancellationToken: token);
                }
                var prior = await Records.Find(s, x => x.Id == record.Id).FirstOrDefaultAsync(token);
                if (prior != null && prior.SentUtc > record.SentUtc.AddMinutes(-1))
                {
                    return false;
                }

                await Records.ReplaceOneAsync(s, x => x.Id == record.Id, record, new ReplaceOptions { IsUpsert = true }, token);
                await context.Database.GetCollection<OutboxRecord>("outbox").InsertOneAsync(s, email, cancellationToken: token);
                return true;
            }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey) { return false; }
    }
    public async Task<bool> VerifyAsync(string id, string email, string hash, DateTime now, CancellationToken ct, string? purpose = null, bool consume = false)
    {
        var record = await Records.FindOneAndUpdateAsync(x => x.Id == id && x.Email == email && (purpose == null || x.Purpose == purpose) && x.ExpiresUtc > now && x.Attempts < 5 && x.VerifiedUtc == null && x.ConsumedBySubmissionKey == null,
            Builders<GuestVerificationRecord>.Update.Inc(x => x.Attempts, 1), new FindOneAndUpdateOptions<GuestVerificationRecord> { ReturnDocument = ReturnDocument.After }, ct);
        if (record == null || record.CodeHash != hash)
        {
            return false;
        }

        var update = Builders<GuestVerificationRecord>.Update.Set(x => x.VerifiedUtc, now);
        if (consume) { update = update.Set(x => x.ConsumedBySubmissionKey, "GuestRecovery"); }
        var result = await Records.UpdateOneAsync(x => x.Id == id && x.Email == email && (purpose == null || x.Purpose == purpose) && x.CodeHash == hash && x.VerifiedUtc == null && x.ExpiresUtc > now && x.ConsumedBySubmissionKey == null,
            update, cancellationToken: ct);
        return result.ModifiedCount == 1;
    }
    public Task<GuestVerificationRecord?> FindAsync(string id, CancellationToken ct) => Records.Find(x => x.Id == id).FirstOrDefaultAsync(ct)!;
}
