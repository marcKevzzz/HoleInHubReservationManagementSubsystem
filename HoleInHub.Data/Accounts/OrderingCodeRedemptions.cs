using HoleInHub.Data.Context;
using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Accounts;

public sealed class OrderingCodeRedemptions(IMongoDbContext context)
{
    public const string CollectionName = "ordering_code_redemptions";

    public async Task<bool> TryRedeemAsync(string id, DateTime expiresUtc, CancellationToken ct)
    {
        try
        {
            await context.Database.GetCollection<BsonDocument>(CollectionName).WithWriteConcern(WriteConcern.WMajority)
                .InsertOneAsync(new BsonDocument { { "_id", id }, { "ExpiresUtc", expiresUtc } }, cancellationToken: ct);
            return true;
        }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }
}
