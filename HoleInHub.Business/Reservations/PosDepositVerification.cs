using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public enum PosDepositResult { Confirmed, Reconciliation, Missing, Conflict, Invalid, Unavailable }

public sealed partial class ReservationService
{
    public async Task<PosDepositResult> VerifyPosDepositAsync(string reference, string paymentReference, string eventId,
        decimal amount, DateTimeOffset verifiedAt, string caller, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (verifiedAt <= DateTimeOffset.UnixEpoch || verifiedAt > now || amount <= 0 || decimal.Round(amount, 2) != amount)
        { return PosDepositResult.Invalid; }
        if (!await persistence.DepositVerificationInstalledAsync(ct)) { return PosDepositResult.Unavailable; }
        var evidence = new PosDeposit(eventId, paymentReference, amount,
            DateTimeOffset.FromUnixTimeMilliseconds(verifiedAt.ToUnixTimeMilliseconds()).UtcDateTime, caller);
        var result = await persistence.VerifyDepositAsync(reference, evidence, now.UtcDateTime, (record, allocationConflict) =>
        {
            if (record.Service != "WholeShop" || record.PolicyVersion < 1 || record.DepositAmount != amount
                || evidence.VerifiedUtc < record.CreatedUtc || record.PaymentStatus is not ("AwaitingDeposit" or "Failed" or "CheckoutCancelled")
                || record.Status is not ("Pending" or "Expired" or "Cancelled" or "Rejected"))
            { return null; }

            var expired = record.ReviewDeadlineUtc <= now.UtcDateTime || record.StartUtc <= now.UtcDateTime;
            if (record.Status == "Pending" && !expired && !record.CancellationRequested && !allocationConflict)
            { return new("DepositReceived", "Confirmed", "Reservation confirmed — deposit verified"); }

            return new("LatePayment", record.Status == "Pending" && (expired || allocationConflict) ? "Expired" : record.Status,
                "Deposit requires reconciliation");
        }, ct);
        return result switch
        {
            DepositWriteResult.Confirmed => PosDepositResult.Confirmed,
            DepositWriteResult.Reconciliation => PosDepositResult.Reconciliation,
            DepositWriteResult.Missing => PosDepositResult.Missing,
            _ => PosDepositResult.Conflict
        };
    }
}
