using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public sealed record PosDepositSubmission(string ExternalId, string CustomerName, string CustomerPhone,
    decimal Amount, string Method, string Reference);

public interface IPosDepositClient
{
    Task<bool> ReportAsync(PosDepositSubmission deposit, CancellationToken ct);
}

public enum StaffDepositDelivery { Sent, Pending, Recorded, Conflict, Invalid, Missing, Disabled, Unavailable }

public sealed partial class ReservationService
{
    public bool StaffDepositReceiptsEnabled => policy.Value.ReservationDepositsEnabled && policy.Value.StaffDepositReceiptsEnabled;

    public async Task<StaffDepositDelivery> RecordStaffDepositAsync(string id, decimal amount, string? method,
        string? reference, string staffId, IPosDepositClient pos, CancellationToken ct)
    {
        if (!StaffDepositReceiptsEnabled) { return StaffDepositDelivery.Disabled; }
        method = method?.Trim();
        reference = reference?.Trim();
        if (amount <= 0 || decimal.Round(amount, 2) != amount || method is not { Length: > 0 and <= 50 }
            || reference is not { Length: > 0 and <= 100 } || method.Any(char.IsControl)
            || reference.Any(char.IsControl) || string.IsNullOrWhiteSpace(staffId))
        { return StaffDepositDelivery.Invalid; }
        if (!await persistence.StaffDepositReceiptsInstalledAsync(ct)) { return StaffDepositDelivery.Unavailable; }
        var booking = await persistence.ByIdAsync(id, ct);
        if (booking is null) { return StaffDepositDelivery.Missing; }

        var name = $"{booking.FirstName} {booking.LastName}".Trim();
        var phone = booking.Phone.Trim();
        if (booking.PosDeposit?.StaffReceipt is null && (name.Length == 0 || phone.Length == 0))
        { return StaffDepositDelivery.Invalid; }

        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var verifiedUtc = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds()).UtcDateTime;
        var evidence = new PosDeposit($"staff-receipt:{id}", reference, amount, verifiedUtc, "staff")
        {
            StaffReceipt = new(staffId, method, name, phone)
        };
        var result = await persistence.VerifyDepositAsync(booking.Reference, evidence, verifiedUtc,
            (record, conflict) => record.DepositAmount == amount &&
                (record.Service == "WholeShop" || record.DepositDeadlineUtc.HasValue)
                ? AdvanceDeposit(record, now, conflict) : null, ct);
        return result is DepositWriteResult.Confirmed or DepositWriteResult.PendingReview or DepositWriteResult.Reconciliation
            ? await SendStaffDepositAsync(id, pos, ct)
            : result == DepositWriteResult.Missing ? StaffDepositDelivery.Missing : StaffDepositDelivery.Conflict;
    }

    public async Task<StaffDepositDelivery> SendStaffDepositAsync(string id, IPosDepositClient pos, CancellationToken ct)
    {
        if (!StaffDepositReceiptsEnabled) { return StaffDepositDelivery.Disabled; }
        var booking = await persistence.ByIdAsync(id, ct);
        if (booking is null) { return StaffDepositDelivery.Missing; }
        if (booking.PosDeposit is not { StaffReceipt: { } receipt } deposit) { return StaffDepositDelivery.Conflict; }
        if (receipt.SentUtc is not null || booking.PosDepositRefund is not null) { return StaffDepositDelivery.Sent; }
        if (booking.Status is "Cancelled" or "No-show") { return StaffDepositDelivery.Recorded; }

        var submission = new PosDepositSubmission(booking.Id, receipt.CustomerName, receipt.CustomerPhone,
            deposit.Amount, receipt.Method, deposit.PaymentReference);
        if (!await pos.ReportAsync(submission, ct)) { return StaffDepositDelivery.Pending; }
        await persistence.MarkStaffDepositSentAsync(id, deposit.EventId, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, ct);
        return StaffDepositDelivery.Sent;
    }
}
