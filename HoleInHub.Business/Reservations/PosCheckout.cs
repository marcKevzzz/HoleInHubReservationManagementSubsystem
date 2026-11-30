using HoleInHub.Data.Reservations;

namespace HoleInHub.Business.Reservations;

public enum SettlementConfirmation { Recorded, Invalid, Disabled, Missing, Conflict, Unsettled, PosMissing, PosUnavailable }

public sealed record PosCheckoutEvidence(string? ReservationId, string? Status, string? BillReference, string? EventId,
    DateTimeOffset? VerifiedAt);

public interface IPosCheckoutClient
{
    Task<PosCheckoutEvidence> LookupAsync(string reservationId, CancellationToken ct);
}

public sealed record SettlementQueueRow(ReservationDto Booking, bool Ready);

public sealed partial class ReservationService
{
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

        var evidence = await pos.LookupAsync(record.Reference, ct);
        if (evidence.Status == "unavailable") { return SettlementConfirmation.PosUnavailable; }
        if (evidence.Status == "missing") { return SettlementConfirmation.PosMissing; }
        if (evidence.ReservationId != record.Reference) { return SettlementConfirmation.Invalid; }
        if (evidence.Status is "unpaid" or "partially_settled") { return SettlementConfirmation.Unsettled; }
        if (evidence.Status != "fully_settled" || evidence.VerifiedAt is not { } verifiedAt
            || evidence.BillReference is not { Length: > 0 and <= 100 } bill || string.IsNullOrWhiteSpace(bill)
            || evidence.EventId is not { Length: > 0 and <= 100 } eventId || string.IsNullOrWhiteSpace(eventId))
        { return SettlementConfirmation.Invalid; }

        return await ConfirmFinalSettlementAsync(record.Reference, bill, eventId, verifiedAt, "pos-checkout-api", ct);
    }

    public async Task<SettlementConfirmation> ConfirmFinalSettlementAsync(string reservationId, string billReference,
        string eventId, DateTimeOffset verifiedAt, string caller, CancellationToken ct)
    {
        if (!policy.Value.RequirePosSettlement) { return SettlementConfirmation.Disabled; }
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (verifiedAt <= DateTimeOffset.UnixEpoch || verifiedAt > now) { return SettlementConfirmation.Invalid; }

        var id = await persistence.FindIdByReferenceAsync(reservationId, ct);
        if (id is null) { return SettlementConfirmation.Missing; }

        var evidence = new PosSettlement(reservationId, billReference,
            DateTimeOffset.FromUnixTimeMilliseconds(verifiedAt.ToUnixTimeMilliseconds()).UtcDateTime, eventId, caller);
        var stored = await persistence.ConfirmSettlementAsync(id, evidence, ct);
        return stored is not null && stored with { ConfirmedByKeyId = caller } == evidence
            ? SettlementConfirmation.Recorded : SettlementConfirmation.Conflict;
    }
}
