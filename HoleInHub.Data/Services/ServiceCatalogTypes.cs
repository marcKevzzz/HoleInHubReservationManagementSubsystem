using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace HoleInHub.Data.Services;

public sealed partial class ServiceCatalogPersistence
{
    private sealed class ServiceType
    {
        [BsonId] public string Key { get; set; } = "";
        public string Name { get; set; } = "";
    }

    private IMongoCollection<ServiceType> Types => context.Database.GetCollection<ServiceType>("service_types");

    public async Task<string[]> GetTypeNamesAsync(CancellationToken ct)
    {
        var registered = await Types.Find(_ => true).Project(type => type.Name).ToListAsync(ct);
        var assigned = await Catalog.Find(service => !service.Deleted && service.BookingTypeName != "")
            .Project(service => service.BookingTypeName).ToListAsync(ct);
        return registered.Concat(assigned).Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private Task LockCatalogAsync(IClientSessionHandle session, CancellationToken ct) =>
        context.Database.GetCollection<BsonDocument>("allocation_guards").UpdateOneAsync(session,
            new BsonDocument("_id", "catalog"), new BsonDocument("$inc", new BsonDocument("version", 1)),
            new UpdateOptions { IsUpsert = true }, ct);

    private async Task<string?> FindTypeNameAsync(IClientSessionHandle session, string name, CancellationToken ct)
    {
        var key = name.ToUpperInvariant();
        var registered = await Types.Find(session, type => type.Key == key).FirstOrDefaultAsync(ct);
        if (registered is not null) { return registered.Name; }
        var assigned = await ReadAssignedTypeNamesAsync(session, ct);
        return assigned.FirstOrDefault(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
    }

    private Task<List<string>> ReadAssignedTypeNamesAsync(IClientSessionHandle session, CancellationToken ct) =>
        Catalog.Find(session, service => !service.Deleted && service.BookingTypeName != "")
            .Project(service => service.BookingTypeName).ToListAsync(ct);

    public async Task RemoveTypeAsync(string name, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var session = await context.Client.StartSessionAsync(cancellationToken: timeout.Token);
        await session.WithTransactionAsync(async (s, token) =>
        {
            await LockCatalogAsync(s, token);
            if ((await ReadAssignedTypeNamesAsync(s, token)).Contains(name, StringComparer.OrdinalIgnoreCase))
            { throw new InvalidOperationException("This type is still assigned to a service."); }

            var key = name.ToUpperInvariant();
            var removed = await Types.DeleteOneAsync(s, type => type.Key == key && type.Name == name, cancellationToken: token);
            if (removed.DeletedCount == 0)
            { throw new InvalidOperationException("This service type changed. Reload and try again."); }
            return true;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), timeout.Token);
    }

    public async Task SaveTypeAsync(string? currentName, string name, string actor, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var session = await context.Client.StartSessionAsync(cancellationToken: timeout.Token);
        await session.WithTransactionAsync(async (s, token) =>
        {
            await LockCatalogAsync(s, token);
            var key = name.ToUpperInvariant();
            var currentKey = currentName?.ToUpperInvariant();
            if (currentKey != key && await FindTypeNameAsync(s, name, token) is not null)
            { throw new InvalidOperationException("A service type already uses that name."); }

            if (currentName is not null)
            {
                var current = await FindTypeNameAsync(s, currentName, token);
                if (!string.Equals(current, currentName, StringComparison.Ordinal))
                { throw new InvalidOperationException("This service type changed. Reload and try again."); }

                var assigned = (await ReadAssignedTypeNamesAsync(s, token))
                    .Where(value => string.Equals(value, currentName, StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
                if (assigned.Length > 0)
                {
                    var filter = Builders<ServiceCatalogRecord>.Filter.In(service => service.BookingTypeName, assigned)
                        & Builders<ServiceCatalogRecord>.Filter.Where(service => !service.Deleted);
                    var update = Builders<ServiceCatalogRecord>.Update.Set(service => service.BookingTypeName, name)
                        .Set(service => service.UpdatedBy, actor).Set(service => service.UpdatedUtc, DateTime.UtcNow)
                        .Inc(service => service.Revision, 1);
                    await Catalog.UpdateManyAsync(s, filter, update, cancellationToken: token);
                }
                if (currentKey != key)
                { await Types.DeleteOneAsync(s, type => type.Key == currentKey, cancellationToken: token); }
            }
            await Types.ReplaceOneAsync(s, type => type.Key == key, new ServiceType { Key = key, Name = name },
                new ReplaceOptions { IsUpsert = true }, token);
            return true;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), timeout.Token);
    }
}
