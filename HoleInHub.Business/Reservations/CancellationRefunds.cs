using System.Security.Cryptography;
using System.Text;
using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public sealed record PosCancellationNotice(string ExternalId, string Reference, string EventId, DateTime CancelledAt);

public interface IPosCancellationClient
{
    Task<bool> ReportAsync(PosCancellationNotice cancellation, CancellationToken ct);
}

public sealed partial class ReservationService
{
    public async Task<PosDepositResult> RecordStaffRefundAsync(string id, decimal amount, string? receipt, string actor, CancellationToken ct)
    {
        receipt = receipt?.Trim();
        if (receipt is not { Length: > 0 and <= 100 } || receipt.Any(char.IsControl)
            || amount <= 0 || decimal.Round(amount, 2) != amount || string.IsNullOrWhiteSpace(actor))
        {
            return PosDepositResult.Invalid;
        }
        var eventId = "staff-refund:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(receipt)));
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return await persistence.RecordStaffDepositRefundAsync(id, eventId, receipt, amount, now, actor, ct) switch
        {
            DepositWriteResult.Refunded => PosDepositResult.Refunded,
            DepositWriteResult.Missing => PosDepositResult.Missing,
            _ => PosDepositResult.Conflict
        };
    }

    public async Task<bool> DeliverNextPosCancellationAsync(IPosCancellationClient pos, CancellationToken ct)
    {
        var booking = await persistence.ClaimPosCancellationAsync((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, ct);
        if (booking?.PosCancellation is not { } delivery) { return false; }
        var notice = new PosCancellationNotice(booking.Id, booking.Reference, $"reservation-cancelled:{booking.Id}", delivery.CancelledUtc);
        if (!await pos.ReportAsync(notice, ct)) { return false; }
        await persistence.MarkPosCancellationDeliveredAsync(booking.Id, delivery.CancelledUtc, ct);
        return true;
    }
}
