using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_038_CancellationRefunds : IMongoMigration
{
    public string MigrationId => "038_CancellationRefunds";
    public string Description => "Track cancellation delivery and staff refund evidence";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(MigrationId + ":v1");

    public async Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        using var cursor = await database.ListCollectionsAsync(
            new ListCollectionsOptions { Filter = new BsonDocument("name", "reservations") }, ct);
        var validator = (await cursor.FirstAsync(ct))["options"]["validator"].AsBsonDocument;
        var fields = validator["$jsonSchema"]["properties"].AsBsonDocument;
        var events = fields["History"]["items"]["properties"]["EventType"]["enum"].AsBsonArray;
        if (!events.Contains("StaffDepositRefunded")) { events.Add("StaffDepositRefunded"); }
        fields["PosDepositRefund"]["properties"]["RefundReference"] = new BsonDocument
        {
            { "bsonType", "string" }, { "minLength", 1 }, { "maxLength", 100 }
        };
        fields["PosCancellation"] = BsonDocument.Parse("""
            { bsonType: "object", required: ["CancelledUtc"],
              properties: { CancelledUtc: { bsonType: "date" }, NextAttemptUtc: { bsonType: "date" } } }
            """);
        await database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "collMod", "reservations" }, { "validator", validator }
        }, cancellationToken: ct);
        await database.GetCollection<BsonDocument>("reservations").Indexes.CreateOneAsync(
            new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("PosCancellation.NextAttemptUtc"),
                new CreateIndexOptions { Name = "ix_pos_cancellation_due", Sparse = true }), cancellationToken: ct);
    }
}
