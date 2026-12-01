using HoleInHub.Data.Migrations.Definitions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed record PosDeposit(string EventId, string PaymentReference,
    [property: BsonRepresentation(BsonType.Decimal128)] decimal Amount, DateTime VerifiedUtc, string KeyId);
public sealed record DepositChange(string PaymentStatus, string ReservationStatus, string NotificationSubject);
public enum DepositWriteResult { Confirmed, Reconciliation, Missing, Conflict }

public sealed partial class ReservationPersistence
{
    public Task<bool> DepositVerificationInstalledAsync(CancellationToken ct) =>
        context.Migrations.Find(x => x.MigrationId == Migration_035_PosDeposits.Id).AnyAsync(ct);

    public async Task<DepositWriteResult> VerifyDepositAsync(string reference, PosDeposit evidence, DateTime now,
        Func<ReservationRecord, bool, DepositChange?> decide, CancellationToken ct)
    {
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(async (s, token) =>
            {
                var record = await Reservations.Find(s, x => x.ReservationId == reference).FirstOrDefaultAsync(token);
                if (record is null) { return DepositWriteResult.Missing; }
                if (record.PosDeposit is { } stored)
                {
                    return stored with { KeyId = evidence.KeyId } == evidence
                        ? DepositResult(record.PaymentStatus)
                        : DepositWriteResult.Conflict;
                }

                await GuardAsync(s, record, token);
                var change = decide(record, false);
                if (change is null) { return DepositWriteResult.Conflict; }
                if (change.ReservationStatus == "Confirmed" && await HasReviewConflictAsync(record, token, s, now))
                {
                    change = decide(record, true)!;
                }
                var update = Builders<ReservationRecord>.Update
                    .Set(x => x.PosDeposit, evidence)
                    .Set(x => x.PaymentReference, evidence.PaymentReference)
                    .Set(x => x.PaymentStatus, change.PaymentStatus)
                    .Set(x => x.Status, change.ReservationStatus)
                    .Inc(x => x.Revision, 1)
                    .Push(x => x.History, new HistoryRecord
                    {
                        EventType = "PosDepositVerified",
                        PreviousReservationStatus = record.Status,
                        ReservationStatus = change.ReservationStatus,
                        Status = change.NotificationSubject,
                        Actor = "POS",
                        AtUtc = now
                    });
                if (change.ReservationStatus == "Expired") { update = update.Set(x => x.CancellationRequested, false); }
                await Reservations.UpdateOneAsync(s, x => x.Id == record.Id, update, cancellationToken: token);
                record.Status = change.ReservationStatus;
                await NotifyAsync(s, record, "pos-deposit", change.NotificationSubject, token);
                return DepositResult(change.PaymentStatus);
            }, new TransactionOptions(ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoWriteException error) when (error.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return DepositWriteResult.Conflict;
        }
    }

    private static DepositWriteResult DepositResult(string paymentStatus) => paymentStatus == "DepositReceived"
        ? DepositWriteResult.Confirmed : DepositWriteResult.Reconciliation;
}
