using HoleInHub.Data.Accounts;
using HoleInHub.Data.Reservations;
using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_039_CustomerBookingLimits : IMongoMigration
{
    public string MigrationId => "039_CustomerBookingLimits";
    public string Description => "Index private reservations by verified booking identity";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(MigrationId + ":v1");

    public async Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        using var collections = await database.ListCollectionsAsync(
            new ListCollectionsOptions { Filter = new BsonDocument("name", "reservations") }, ct);
        var validator = (await collections.FirstAsync(ct))["options"]["validator"].AsBsonDocument;
        validator["$jsonSchema"]["properties"]["BookingCustomerKey"] = BsonDocument.Parse(
            """{ bsonType: "string", pattern: "^[0-9a-f]{64}$" }""");
        await database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "collMod", "reservations" }, { "validator", validator }
        }, cancellationToken: ct);

        var bookings = database.GetCollection<ReservationRecord>("reservations");
        var accounts = database.GetCollection<AccountRecord>(AccountPersistence.AccountCollection);
        var accountFilter = Builders<AccountRecord>.Filter;
        var filter = Builders<ReservationRecord>.Filter;
        var missingKey = filter.Eq(x => x.BookingCustomerKey, null);
        using var cursor = await bookings.Find(missingKey & filter.Where(x => x.ClassSessionId == null && x.PackageId == null))
            .Project(x => new { x.Id, x.AccountId, x.CustomerAccountId, x.Email, x.EmailVerificationId })
            .ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            var batch = cursor.Current.ToArray();
            var accountIds = batch.Select(x => x.CustomerAccountId ?? x.AccountId)
                .Where(id => !id.StartsWith("guest:", StringComparison.Ordinal) && !id.StartsWith("staff:", StringComparison.Ordinal))
                .Distinct().ToArray();
            var verified = (await accounts.Find(accountFilter.Eq(x => x.EmailConfirmed, true)
                    & accountFilter.In(x => x.Id, accountIds))
                .Project(x => new { x.Id, x.Email }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Email);
            var updates = new List<WriteModel<ReservationRecord>>();
            foreach (var booking in batch)
            {
                var email = booking.AccountId.StartsWith("guest:", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(booking.EmailVerificationId)
                    ? booking.Email : verified.GetValueOrDefault(booking.CustomerAccountId ?? booking.AccountId);
                if (string.IsNullOrWhiteSpace(email)) { continue; }
                updates.Add(new UpdateOneModel<ReservationRecord>(missingKey & filter.Eq(x => x.Id, booking.Id),
                    Builders<ReservationRecord>.Update.Set(x => x.BookingCustomerKey, CustomerBookingLimits.KeyFor(email))));
            }
            if (updates.Count > 0) { await bookings.BulkWriteAsync(updates, cancellationToken: ct); }
        }

        await bookings.Indexes.CreateOneAsync(new CreateIndexModel<ReservationRecord>(
            Builders<ReservationRecord>.IndexKeys.Ascending(x => x.BookingCustomerKey).Ascending(x => x.EndUtc),
            new CreateIndexOptions<ReservationRecord>
            {
                Name = "ix_verified_booking_customer_end",
                PartialFilterExpression = filter.Type(x => x.BookingCustomerKey, BsonType.String)
            }), cancellationToken: ct);
    }
}
