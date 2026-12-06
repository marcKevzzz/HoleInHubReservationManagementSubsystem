using HoleInHub.Data.Migrations.Definitions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed record PosDeposit(string EventId, string PaymentReference,
    [property: BsonRepresentation(BsonType.Decimal128)] decimal Amount, DateTime VerifiedUtc, string KeyId)
{
    [BsonIgnoreIfNull] public string? Result { get; init; }
    [BsonIgnoreIfNull] public StaffDepositReceipt? StaffReceipt { get; init; }
    [BsonIgnoreIfNull] public string? RefundReference { get; init; }
}
public sealed record StaffDepositReceipt(string StaffId, string Method, string CustomerName, string CustomerPhone,
    [property: BsonIgnoreIfNull] DateTime? SentUtc = null);
public sealed record DepositChange(string PaymentStatus, string ReservationStatus, string NotificationSubject);
public enum DepositWriteResult { Confirmed, PendingReview, Reconciliation, Refunded, Missing, Conflict }

public sealed partial class ReservationPersistence
{
    public bool IsLocalTestDatabase => context.Database.DatabaseNamespace.DatabaseName.StartsWith("test_", StringComparison.Ordinal)
        && context.Client.Settings.Servers.All(server => server.Host == "localhost"
            || System.Net.IPAddress.TryParse(server.Host, out var address) && System.Net.IPAddress.IsLoopback(address));

    public bool IsHostedDemoDatabase => context.Database.DatabaseNamespace.DatabaseName.StartsWith("hih_demo_", StringComparison.Ordinal);

    public Task<bool> DepositVerificationInstalledAsync(CancellationToken ct) =>
        context.Migrations.Find(x => x.MigrationId == Migration_035_PosDeposits.Id).AnyAsync(ct);

    public Task<bool> StaffDepositReceiptsInstalledAsync(CancellationToken ct) =>
        context.Migrations.Find(x => x.MigrationId == Migration_037_StaffDepositReceipts.Id).AnyAsync(ct);

    public Task MarkStaffDepositSentAsync(string id, string eventId, DateTime sentUtc, CancellationToken ct) =>
        Reservations.UpdateOneAsync(x => x.Id == id && x.PosDeposit!.EventId == eventId
            && x.PosDeposit.StaffReceipt != null && x.PosDeposit.StaffReceipt.SentUtc == null,
            Builders<ReservationRecord>.Update.Set(x => x.PosDeposit!.StaffReceipt!.SentUtc, sentUtc), cancellationToken: ct);

    public async Task<DepositWriteResult> RecordDepositRefundAsync(string reference, PosDeposit evidence, CancellationToken ct)
    {
        var booking = await Reservations.Find(x => x.ReservationId == reference).FirstOrDefaultAsync(ct);
        if (booking is null) { return DepositWriteResult.Missing; }
        return await SaveDepositRefundAsync(booking, evidence, ct);
    }

    public async Task<DepositWriteResult> RecordStaffDepositRefundAsync(string id, string eventId, string refundReference,
        decimal amount, DateTime now, string actor, CancellationToken ct)
    {
        var booking = await ByIdAsync(id, ct);
        if (booking is null) { return DepositWriteResult.Missing; }
        if (booking.Status != "Cancelled" || booking.PosDeposit is not { } deposit) { return DepositWriteResult.Conflict; }
        var evidence = new PosDeposit(eventId, deposit.PaymentReference, amount, now, actor) { RefundReference = refundReference };
        return await SaveDepositRefundAsync(booking, evidence, ct);
    }

    private async Task<DepositWriteResult> SaveDepositRefundAsync(ReservationRecord booking, PosDeposit evidence, CancellationToken ct)
    {
        bool Matches(PosDeposit stored) => evidence.RefundReference is not null
            ? stored.RefundReference == evidence.RefundReference && stored.Amount == evidence.Amount && stored.PaymentReference == evidence.PaymentReference
            : stored with { KeyId = evidence.KeyId } == evidence;
        if (booking.PosDepositRefund is { } stored)
        { return Matches(stored) ? DepositWriteResult.Refunded : DepositWriteResult.Conflict; }
        if (booking.Status is not ("Expired" or "Cancelled" or "Rejected") || booking.PosDeposit is not { } deposit
            || deposit.Amount != evidence.Amount || deposit.PaymentReference != evidence.PaymentReference
            || deposit.VerifiedUtc > evidence.VerifiedUtc || deposit.EventId == evidence.EventId)
        { return DepositWriteResult.Conflict; }

        var update = Builders<ReservationRecord>.Update.Set(x => x.PosDepositRefund, evidence)
            .Set(x => x.PaymentStatus, "Refunded").Inc(x => x.Revision, 1)
            .Push(x => x.History, new HistoryRecord
            {
                EventType = evidence.RefundReference is null ? "PosDepositRefunded" : "StaffDepositRefunded",
                ReservationStatus = booking.Status,
                Status = "Deposit refunded",
                Actor = evidence.RefundReference is null ? "POS" : evidence.KeyId,
                AtUtc = evidence.VerifiedUtc
            });
        try
        {
            var result = await Reservations.UpdateOneAsync(x => x.Id == booking.Id && x.Revision == booking.Revision
                && x.PosDepositRefund == null, update, cancellationToken: ct);
            if (result.ModifiedCount == 1) { return DepositWriteResult.Refunded; }
            var latest = await Reservations.Find(x => x.Id == booking.Id).Project(x => x.PosDepositRefund).FirstOrDefaultAsync(ct);
            return latest is not null && Matches(latest)
                ? DepositWriteResult.Refunded : DepositWriteResult.Conflict;
        }
        catch (MongoWriteException error) when (error.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        { return DepositWriteResult.Conflict; }
    }

    public async Task<DepositWriteResult> VerifyDepositAsync(string reference, PosDeposit? evidence, DateTime now,
        Func<ReservationRecord, bool, DepositChange?> decide, CancellationToken ct)
    {
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(async (s, token) =>
            {
                var record = await Reservations.Find(s, x => x.ReservationId == reference).FirstOrDefaultAsync(token);
                if (record is null) { return DepositWriteResult.Missing; }
                if (record.DemoDepositCheckout && evidence is not null) { return DepositWriteResult.Conflict; }
                if (record.PosDeposit is { } stored)
                {
                    if (evidence is null) { return DepositWriteResult.Conflict; }
                    var replay = stored.StaffReceipt is { } receipt
                        ? stored.Amount == evidence.Amount && stored.PaymentReference == evidence.PaymentReference
                            && (evidence.StaffReceipt is null || receipt.Method == evidence.StaffReceipt.Method)
                        : stored with { KeyId = evidence.KeyId, Result = null } == evidence;
                    return replay
                        ? (stored.Result is null ? DepositResult(record.PaymentStatus, "Confirmed") : Enum.Parse<DepositWriteResult>(stored.Result))
                        : DepositWriteResult.Conflict;
                }

                await GuardAsync(s, record, token);
                if (evidence is null && record.PaymentStatus == "DepositReceived"
                    && record.History.Any(item => item.EventType == "DemoPaymentRecorded" && item.Actor == "Local checkout"))
                { return DepositResult(record.PaymentStatus, record.Status); }
                var change = decide(record, false);
                if (change is null) { return DepositWriteResult.Conflict; }
                if (change.PaymentStatus == "DepositReceived" && record.ClassSessionId is null
                    && await HasReviewConflictAsync(record, token, s, now))
                {
                    change = decide(record, true);
                    if (change is null) { return DepositWriteResult.Conflict; }
                }
                var outcome = DepositResult(change.PaymentStatus, change.ReservationStatus);
                var update = Builders<ReservationRecord>.Update
                    .Set(x => x.PaymentStatus, change.PaymentStatus)
                    .Set(x => x.Status, change.ReservationStatus)
                    .Inc(x => x.Revision, 1)
                    .Push(x => x.History, new HistoryRecord
                    {
                        EventType = evidence is null ? "DemoPaymentRecorded"
                            : evidence.StaffReceipt is null ? "PosDepositVerified" : "StaffDepositRecorded",
                        PreviousReservationStatus = record.Status,
                        ReservationStatus = change.ReservationStatus,
                        Status = change.NotificationSubject,
                        Actor = evidence is null ? "Local checkout" : evidence.StaffReceipt is null ? "POS" : "Venue staff",
                        AtUtc = now
                    });
                if (evidence is not null)
                {
                    update = update.Set(x => x.PosDeposit, evidence with { Result = outcome.ToString() })
                        .Set(x => x.PaymentReference, evidence.PaymentReference);
                }
                if (change.ReservationStatus == "Expired")
                {
                    update = update.Set(x => x.CancellationRequested, false);
                    if (record.ClassSessionId is not null)
                    {
                        await CancelFamilySeatsAsync(s, record, token);
                        update = update.Set(x => x.Learners, record.Learners);
                        if (record.PackageSeats is not null) { update = update.Set(x => x.PackageSeats, record.PackageSeats); }
                    }
                }
                await Reservations.UpdateOneAsync(s, x => x.Id == record.Id, update, cancellationToken: token);
                record.Status = change.ReservationStatus;
                await NotifyAsync(s, record, evidence is null ? "preview-deposit" : "pos-deposit", change.NotificationSubject, token);
                return outcome;
            }, new TransactionOptions(ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoWriteException error) when (error.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return DepositWriteResult.Conflict;
        }
    }

    private static DepositWriteResult DepositResult(string paymentStatus, string reservationStatus) => paymentStatus != "DepositReceived"
        ? DepositWriteResult.Reconciliation : reservationStatus == "Pending" ? DepositWriteResult.PendingReview : DepositWriteResult.Confirmed;
}
