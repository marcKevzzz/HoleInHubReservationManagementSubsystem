using HoleInHub.Data.Reservations;
using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_035_PosDeposits : IMongoMigration
{
    public const string Id = "035_PosDeposits";
    public string MigrationId => Id;
    public string Description => "Record verified POS deposit evidence and prevent its reuse across reservations";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(Id + ":v1:evidence:unique-event:unique-reference");

    public async Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        using var cursor = await database.ListCollectionsAsync(new ListCollectionsOptions { Filter = new BsonDocument("name", "reservations") }, ct);
        var validator = (await cursor.FirstAsync(ct))["options"]["validator"].AsBsonDocument;
        var fields = validator["$jsonSchema"]["properties"].AsBsonDocument;
        var history = fields["History"]["items"]["properties"].AsBsonDocument;
        var events = history["EventType"]["enum"].AsBsonArray;
        if (!events.Contains("PosDepositVerified")) { events.Add("PosDepositVerified"); }
        fields["PosDeposit"] = BsonDocument.Parse("""
            { bsonType: "object", required: ["EventId","PaymentReference","Amount","VerifiedUtc","KeyId"],
              properties: { EventId: { bsonType: "string", minLength: 1, maxLength: 100 },
                            PaymentReference: { bsonType: "string", minLength: 1, maxLength: 100 },
                            Amount: { bsonType: "decimal", minimum: 0.01 },
                            VerifiedUtc: { bsonType: "date" }, KeyId: { bsonType: "string", minLength: 1 } } }
            """);
        await database.RunCommandAsync<BsonDocument>(new BsonDocument { { "collMod", "reservations" }, { "validator", validator } }, cancellationToken: ct);

        var reservations = database.GetCollection<ReservationRecord>("reservations");
        await reservations.Indexes.CreateManyAsync(
        [
            new(Builders<ReservationRecord>.IndexKeys.Ascending("PosDeposit.EventId"),
                new CreateIndexOptions { Name = "ux_pos_deposit_event", Sparse = true, Unique = true }),
            new(Builders<ReservationRecord>.IndexKeys.Ascending("PosDeposit.PaymentReference"),
                new CreateIndexOptions { Name = "ux_pos_deposit_reference", Sparse = true, Unique = true })
        ], ct);
    }
}
