using HoleInHub.Data.Accounts;
using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_033_OrderingCodeRedemptions : IMongoMigration
{
    public string MigrationId => "033_OrderingCodeRedemptions";
    public string Description => "Expire spent Ordering authorization-code markers";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(MigrationId + ":v1");

    public Task UpAsync(IMongoDatabase database, CancellationToken ct) =>
        database.GetCollection<BsonDocument>(OrderingCodeRedemptions.CollectionName).Indexes.CreateOneAsync(
            new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("ExpiresUtc"),
                new CreateIndexOptions { ExpireAfter = TimeSpan.Zero }), cancellationToken: ct);
}
