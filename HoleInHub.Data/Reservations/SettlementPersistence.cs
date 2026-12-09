using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed partial class ReservationPersistence
{
    public async Task<IReadOnlyList<ReservationRecord>> ReadCheckedInForSettlementAsync(string? reference, CancellationToken ct)
    {
        var checkedIn = Builders<ReservationRecord>.Filter.Eq(x => x.Status, "Checked-In");
        if (reference is not null) { checkedIn &= StaffBookingSearchFilter(reference); }
        return await Reservations.Find(checkedIn).SortBy(x => x.EndUtc).ThenBy(x => x.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ReservationRecord>> ReadSettlementQueueAsync(string? reference, int page, CancellationToken ct)
    {
        var filters = Builders<ReservationRecord>.Filter;
        var waiting = filters.Eq(x => x.Status, "Awaiting settlement") & filters.Ne(x => x.CheckedOutUtc, null);
        if (reference is not null) { waiting &= StaffBookingSearchFilter(reference); }
        return await Reservations.Aggregate().Match(waiting)
            .AppendStage<ReservationRecord>(BsonDocument.Parse("""
                { "$set": { "settlementPriority": { "$ne": [{ "$ifNull": ["$FinalSettlement", null] }, null] } } }
                """))
            .Sort(Builders<ReservationRecord>.Sort.Descending("settlementPriority")
                .Ascending(x => x.CheckedOutUtc).Ascending(x => x.Id))
            .Skip((page - 1) * 20).Limit(21)
            .AppendStage<ReservationRecord>(new BsonDocument("$unset", "settlementPriority"))
            .ToListAsync(ct);
    }

    public async Task<PosSettlement?> ConfirmSettlementAsync(string id, PosSettlement evidence, CancellationToken ct)
    {
        var filter = Builders<ReservationRecord>.Filter;
        var booking = filter.Eq(x => x.Id, id) & filter.Eq(x => x.ReservationId, evidence.ReservationId);
        var eligible = booking & filter.In(x => x.Status, ["Checked-In", "Awaiting settlement"])
            & filter.Eq(x => x.FinalSettlement, null) & filter.Lte(x => x.CreatedUtc, evidence.VerifiedUtc);
        var update = Builders<ReservationRecord>.Update.Set(x => x.FinalSettlement, evidence).Inc(x => x.Revision, 1);
        if ((await Reservations.UpdateOneAsync(eligible, update, cancellationToken: ct)).ModifiedCount == 1)
        {
            return evidence;
        }
        return await Reservations.Find(booking).Project(x => x.FinalSettlement).FirstOrDefaultAsync(ct);
    }
}
