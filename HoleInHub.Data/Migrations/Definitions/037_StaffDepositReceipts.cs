using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_037_StaffDepositReceipts : IMongoMigration
{
    public const string Id = "037_StaffDepositReceipts";
    public string MigrationId => Id;
    public string Description => "Store authorized staff deposit receipts and POS delivery status";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(Id + ":v1");

    public async Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        using var cursor = await database.ListCollectionsAsync(
            new ListCollectionsOptions { Filter = new BsonDocument("name", "reservations") }, ct);
        var validator = (await cursor.FirstAsync(ct))["options"]["validator"].AsBsonDocument;
        var fields = validator["$jsonSchema"]["properties"].AsBsonDocument;
        var events = fields["History"]["items"]["properties"]["EventType"]["enum"].AsBsonArray;
        if (!events.Contains("StaffDepositRecorded")) { events.Add("StaffDepositRecorded"); }
        fields["PosDeposit"]["properties"]["StaffReceipt"] = BsonDocument.Parse("""
            { bsonType: "object", required: ["StaffId", "Method", "CustomerName", "CustomerPhone"],
              properties: { StaffId: { bsonType: "string", minLength: 1 },
                            Method: { bsonType: "string", minLength: 1, maxLength: 50 },
                            CustomerName: { bsonType: "string", minLength: 1 },
                            CustomerPhone: { bsonType: "string", minLength: 1 },
                            SentUtc: { bsonType: "date" } } }
            """);
        await database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "collMod", "reservations" }, { "validator", validator }
        }, cancellationToken: ct);
    }
}
