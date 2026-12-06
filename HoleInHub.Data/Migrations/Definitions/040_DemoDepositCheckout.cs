using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_040_DemoDepositCheckout : IMongoMigration
{
    public string MigrationId => "040_DemoDepositCheckout";
    public string Description => "Store the checkout mode for new demo deposit reservations";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(MigrationId + ":v1");

    public async Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        using var cursor = await database.ListCollectionsAsync(
            new ListCollectionsOptions { Filter = new BsonDocument("name", "reservations") }, ct);
        var validator = (await cursor.FirstAsync(ct))["options"]["validator"].AsBsonDocument;
        validator["$jsonSchema"]["properties"]["DemoDepositCheckout"] = new BsonDocument("bsonType", "bool");
        await database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "collMod", "reservations" }, { "validator", validator }
        }, cancellationToken: ct);
    }
}
