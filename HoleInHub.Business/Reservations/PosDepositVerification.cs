using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public enum PosDepositResult { Confirmed, PendingReview, Reconciliation, Refunded, Missing, Conflict, Invalid, Unavailable }

public sealed record PosDepositDue(string Id, string Reference, decimal Amount, DateTime Deadline, string Currency = "PHP");

public sealed partial class ReservationService
{
    public bool CanPreviewDeposits(bool hostedDemo) => policy.Value.ReservationDepositsEnabled
        && policy.Value.PreviewDepositsEnabled
        && (hostedDemo
            ? persistence.IsHostedDemoDatabase && !policy.Value.StaffDepositReceiptsEnabled && !policy.Value.RequirePosSettlement
            : persistence.IsLocalTestDatabase);

    public async Task<bool> CompletePreviewDepositAsync(string reference, bool allowIsolatedPreview, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var result = await persistence.VerifyDepositAsync(reference, null, now.UtcDateTime,
            (record, conflict) => record.DepositDeadlineUtc.HasValue && record.DepositAmount > 0
                && (record.DemoDepositCheckout ? policy.Value.DemoDepositCheckoutEnabled : allowIsolatedPreview)
                ? AdvanceDeposit(record, now, conflict, noCharge: true) : null, ct);
        return result is DepositWriteResult.Confirmed or DepositWriteResult.PendingReview;
    }

    public async Task<PosDepositDue?> GetPosDepositDueAsync(string reference, CancellationToken ct)
    {
        var id = await persistence.FindIdByReferenceAsync(reference, ct);
        var booking = id is null ? null : await persistence.ByIdAsync(id, ct);
        if (booking is not { Status: "Pending", PaymentStatus: "AwaitingDeposit", CancellationRequested: false, DepositAmount: > 0, DemoDepositCheckout: false })
        { return null; }
        var deadline = booking.DepositDeadlineUtc ?? booking.ReviewDeadlineUtc;
        return deadline > (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime
            ? new(booking.Id, booking.Reference, booking.DepositAmount.Value, deadline)
            : null;
    }

    public async Task<PosDepositResult> VerifyPosDepositAsync(string reference, string paymentReference, string eventId,
        decimal amount, DateTimeOffset verifiedAt, string caller, CancellationToken ct, bool refund = false)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (verifiedAt <= DateTimeOffset.UnixEpoch || verifiedAt > now || amount <= 0 || decimal.Round(amount, 2) != amount)
        { return PosDepositResult.Invalid; }
        if (!await persistence.DepositVerificationInstalledAsync(ct)) { return PosDepositResult.Unavailable; }
        var evidence = new PosDeposit(eventId, paymentReference, amount,
            DateTimeOffset.FromUnixTimeMilliseconds(verifiedAt.ToUnixTimeMilliseconds()).UtcDateTime, caller);
        var result = refund
            ? await persistence.RecordDepositRefundAsync(reference, evidence, ct)
            : await persistence.VerifyDepositAsync(reference, evidence, now.UtcDateTime, (record, allocationConflict) =>
        {
            if (record.Service != "WholeShop" && record.DepositDeadlineUtc is null || record.DepositAmount != amount
                || evidence.VerifiedUtc < record.CreatedUtc) { return null; }
            return AdvanceDeposit(record, now, allocationConflict);
        }, ct);
        return result switch
        {
            DepositWriteResult.Confirmed => PosDepositResult.Confirmed,
            DepositWriteResult.PendingReview => PosDepositResult.PendingReview,
            DepositWriteResult.Refunded => PosDepositResult.Refunded,
            DepositWriteResult.Reconciliation => PosDepositResult.Reconciliation,
            DepositWriteResult.Missing => PosDepositResult.Missing,
            _ => PosDepositResult.Conflict
        };
    }

    private static DepositChange? AdvanceDeposit(ReservationRecord record, DateTimeOffset now, bool allocationConflict, bool noCharge = false)
    {
        if (record.PolicyVersion < 1 || record.PaymentStatus is not ("AwaitingDeposit" or "Failed" or "CheckoutCancelled")
            || record.Status is not ("Pending" or "Expired" or "Cancelled" or "Rejected")) { return null; }

        var deadline = record.DepositDeadlineUtc ?? record.ReviewDeadlineUtc;
        var staffCreated = record.AccountId.StartsWith("staff:", StringComparison.Ordinal);
        var expired = deadline <= now.UtcDateTime || (staffCreated ? record.EndUtc : record.StartUtc) <= now.UtcDateTime;
        if (record.Status == "Pending" && !expired && !record.CancellationRequested && !allocationConflict)
        {
            return new("DepositReceived", "Confirmed", noCharge
                ? "Reservation confirmed — demo deposit paid" : "Reservation confirmed — deposit verified");
        }

        return noCharge ? null : new("LatePayment", record.Status == "Pending" && (expired || allocationConflict) ? "Expired" : record.Status,
            "Deposit requires reconciliation");
    }
}
