using HoleInHub.Data.Context;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace HoleInHub.Data.Integrations;

public sealed record IntegrationKey(string Id, string Name, string Digest, string[] Permissions, DateTime ExpiresUtc, bool Revoked)
{
    public string Subsystem { get; init; } = "POS";
    public bool Deleted { get; init; }
    [BsonIgnoreIfNull] public DateTime? PausedUntilUtc { get; init; }
}
public sealed record IntegrationRequest(string Id, string? KeyId, string Route, int Status, DateTime AtUtc, long DurationMs)
{
    [BsonIgnoreIfDefault] public bool KeyPaused { get; init; }
}

public sealed class IntegrationStore(IMongoDbContext context)
{
    private IMongoCollection<IntegrationKey> Keys => context.Database.GetCollection<IntegrationKey>("integration_keys");
    private IMongoCollection<IntegrationRequest> Requests => context.Database.GetCollection<IntegrationRequest>("integration_requests");
    public async Task<bool> TryAddAsync(IntegrationKey key, CancellationToken ct)
    {
        try { await Keys.InsertOneAsync(key, cancellationToken: ct); return true; }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey) { return false; }
    }
    // Missing Deleted on older keys means the key is still listed.
    private static readonly FilterDefinition<IntegrationKey> Visible = Builders<IntegrationKey>.Filter.Ne(k => k.Deleted, true);
    public Task<IntegrationKey> FindAsync(string id, CancellationToken ct) => Keys.Find(Visible & Builders<IntegrationKey>.Filter.Eq(k => k.Id, id)).FirstOrDefaultAsync(ct);
    public Task<List<IntegrationKey>> ListAsync(CancellationToken ct) => Keys.Find(Visible).SortBy(k => k.Name).Limit(200).ToListAsync(ct);
    public Task DeleteAsync(string id, CancellationToken ct) => Keys.UpdateOneAsync(k => k.Id == id,
        Builders<IntegrationKey>.Update.Set(k => k.Deleted, true).Set(k => k.Digest, ""), cancellationToken: ct);
    public async Task<bool> SetPauseAsync(string id, DateTime now, DateTime? until, CancellationToken ct)
    {
        var update = until.HasValue ? Builders<IntegrationKey>.Update.Set(k => k.PausedUntilUtc, until)
            : Builders<IntegrationKey>.Update.Unset(k => k.PausedUntilUtc);
        var result = await Keys.UpdateOneAsync(Visible & Builders<IntegrationKey>.Filter.Where(k =>
            k.Id == id && !k.Revoked && k.ExpiresUtc > now), update, cancellationToken: ct);
        return result.MatchedCount > 0;
    }
    public Task LogAsync(IntegrationRequest entry, CancellationToken ct) => Requests.InsertOneAsync(entry, cancellationToken: ct);
    public Task<List<IntegrationRequest>> LogsAsync(string? key, int skip, int limit, CancellationToken ct)
    {
        var filter = key is null ? Builders<IntegrationRequest>.Filter.Empty : Builders<IntegrationRequest>.Filter.Eq(r => r.KeyId, key);
        return Requests.Find(filter).SortByDescending(r => r.AtUtc).ThenByDescending(r => r.Id).Skip(skip).Limit(limit).ToListAsync(ct);
    }

    public async Task<Dictionary<string, string>> LogKeyNamesAsync(string[] ids, CancellationToken ct)
    {
        // Deleted keys retain their names for historical request logs.
        var keys = await Keys.Find(Builders<IntegrationKey>.Filter.In(k => k.Id, ids))
            .Project(k => new { k.Id, k.Name }).ToListAsync(ct);
        return keys.ToDictionary(k => k.Id, k => k.Name);
    }
}

