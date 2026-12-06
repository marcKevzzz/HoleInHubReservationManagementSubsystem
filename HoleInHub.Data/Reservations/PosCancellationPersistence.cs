using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed record PosCancellation(DateTime CancelledUtc,
    [property: BsonIgnoreIfNull] DateTime? NextAttemptUtc);

public sealed partial class ReservationPersistence
{
    public Task<ReservationRecord?> ClaimPosCancellationAsync(DateTime now, CancellationToken ct)
    {
        var filter = Builders<ReservationRecord>.Filter.Lte(x => x.PosCancellation!.NextAttemptUtc, now)
            & Builders<ReservationRecord>.Filter.Ne(x => x.PosCancellation!.NextAttemptUtc, null)
            & Builders<ReservationRecord>.Filter.Eq(x => x.Status, "Cancelled");
        var update = Builders<ReservationRecord>.Update.Set(x => x.PosCancellation!.NextAttemptUtc, now.AddMinutes(2));
        return Reservations.FindOneAndUpdateAsync(filter, update, new FindOneAndUpdateOptions<ReservationRecord>
        {
            Sort = Builders<ReservationRecord>.Sort.Ascending(x => x.PosCancellation!.NextAttemptUtc),
            ReturnDocument = ReturnDocument.After
        }, ct)!;
    }

    public Task MarkPosCancellationDeliveredAsync(string id, DateTime cancelledUtc, CancellationToken ct) =>
        Reservations.UpdateOneAsync(x => x.Id == id && x.PosCancellation!.CancelledUtc == cancelledUtc,
            Builders<ReservationRecord>.Update.Unset(x => x.PosCancellation!.NextAttemptUtc), cancellationToken: ct);
}
