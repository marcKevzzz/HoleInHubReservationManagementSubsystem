using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public enum SettlementConfirmation { Recorded, Invalid, Disabled, Missing, Conflict, Unsettled, PosMissing, PosUnavailable, AwaitingPosConfirmation }

public enum PosBillingStatus { OpenBalance, AllPaid, Missing, Unavailable, Invalid }

public interface IPosCheckoutClient
{
    Task<PosBillingStatus> LookupAsync(string reservationId, CancellationToken ct);
}

public sealed record SettlementQueueRow(ReservationDto Booking, bool Ready);

public sealed partial class ReservationService
{
    public async Task<IReadOnlyList<ReservationDto>> GetCheckedInForSettlementAsync(string? reference, CancellationToken ct)
    {
        var records = await persistence.ReadCheckedInForSettlementAsync(reference, ct);
        return records.Select(Map).ToArray();
    }

    public async Task<IReadOnlyList<SettlementQueueRow>> GetSettlementQueueAsync(string? reference, int page, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var records = await persistence.ReadSettlementQueueAsync(reference, page, ct);
        return records.Select(record => new SettlementQueueRow(Map(record), AttendanceRules.HasFinalSettlement(record, now))).ToArray();
    }

    public async Task<SettlementConfirmation> CheckPosCheckoutAsync(string id, IPosCheckoutClient pos, CancellationToken ct)
    {
        var record = await persistence.ByIdAsync(id, ct);
        if (record is null) { return SettlementConfirmation.Missing; }
        if (record.Status != AttendanceRules.AwaitingSettlement || !record.CheckedOutUtc.HasValue)
        { return SettlementConfirmation.Conflict; }
        if (AttendanceRules.HasFinalSettlement(record, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime))
        { return SettlementConfirmation.Recorded; }
        if (!policy.Value.RequirePosSettlement) { return SettlementConfirmation.Disabled; }

        var status = await pos.LookupAsync(record.Id, ct);
        var latest = await persistence.ByIdAsync(id, ct);
        if (latest is null) { return SettlementConfirmation.Missing; }
        if (AttendanceRules.HasFinalSettlement(latest, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime))
        { return SettlementConfirmation.Recorded; }
        return status switch
        {
            PosBillingStatus.OpenBalance => SettlementConfirmation.Unsettled,
            PosBillingStatus.AllPaid => SettlementConfirmation.AwaitingPosConfirmation,
            PosBillingStatus.Missing => SettlementConfirmation.PosMissing,
            PosBillingStatus.Unavailable => SettlementConfirmation.PosUnavailable,
            _ => SettlementConfirmation.Invalid
        };
    }

    public async Task<SettlementConfirmation> ConfirmFinalSettlementAsync(string reservationId, string billReference,
        string eventId, DateTimeOffset verifiedAt, string caller, CancellationToken ct)
    {
        if (!policy.Value.RequirePosSettlement) { return SettlementConfirmation.Disabled; }
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (verifiedAt <= DateTimeOffset.UnixEpoch || verifiedAt > now) { return SettlementConfirmation.Invalid; }

        var booking = await persistence.ByIdAsync(reservationId, ct);
        var id = booking?.Id ?? await persistence.FindIdByReferenceAsync(reservationId, ct);
        if (id is null) { return SettlementConfirmation.Missing; }

        var evidence = new PosSettlement(booking?.Reference ?? reservationId, billReference,
            DateTimeOffset.FromUnixTimeMilliseconds(verifiedAt.ToUnixTimeMilliseconds()).UtcDateTime, eventId, caller);
        var stored = await persistence.ConfirmSettlementAsync(id, evidence, ct);
        return stored is not null && stored with { ConfirmedByKeyId = caller } == evidence
            ? SettlementConfirmation.Recorded : SettlementConfirmation.Conflict;
    }
}
