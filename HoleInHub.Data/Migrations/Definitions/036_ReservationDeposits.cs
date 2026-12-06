using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_036_ReservationDeposits : IMongoMigration
{
    public string MigrationId => "036_ReservationDeposits";
    public string Description => "Install optional reservation deposit deadlines";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(MigrationId + ":v1");

    public async Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        using var cursor = await database.ListCollectionsAsync(
            new ListCollectionsOptions { Filter = new BsonDocument("name", "reservations") }, ct);
        var validator = (await cursor.FirstAsync(ct))["options"]["validator"].AsBsonDocument;
        var properties = validator["$jsonSchema"]["properties"].AsBsonDocument;
        var paymentStates = properties["PaymentStatus"]["enum"].AsBsonArray;
        if (!paymentStates.Contains("Refunded")) { paymentStates.Add("Refunded"); }
        var events = properties["History"]["items"]["properties"]["EventType"]["enum"].AsBsonArray;
        if (!events.Contains("PosDepositRefunded")) { events.Add("PosDepositRefunded"); }
        properties["DepositDeadlineUtc"] = new BsonDocument("bsonType", "date");
        properties["PosDepositRefund"] = properties["PosDeposit"].DeepClone();
        await database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "collMod", "reservations" },
            { "validator", validator }
        }, cancellationToken: ct);
        await database.GetCollection<BsonDocument>("reservations").Indexes.CreateOneAsync(
            new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("PosDepositRefund.EventId"),
                new CreateIndexOptions { Name = "ux_pos_deposit_refund_event", Unique = true, Sparse = true }),
            cancellationToken: ct);
    }
}
