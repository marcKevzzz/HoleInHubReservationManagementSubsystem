using HoleInHub.Data.Reservations;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_035_AccountReservationHistory : IMongoMigration
{
    public string MigrationId => "035_AccountReservationHistory";
    public string Description => "Index account reservation history pages, status filters and counts";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute(MigrationId + ":owner-start-id:owner-status-start-id:owner-status-end:v1");

    public Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        var keys = Builders<ReservationRecord>.IndexKeys;
        return database.GetCollection<ReservationRecord>("reservations").Indexes.CreateManyAsync(
        [
            new(keys.Ascending(x => x.AccountId).Ascending(x => x.StartUtc).Ascending(x => x.Id),
                new CreateIndexOptions { Name = "ix_reservations_owner_start_id" }),
            new(keys.Ascending(x => x.AccountId).Ascending(x => x.Status).Ascending(x => x.StartUtc).Ascending(x => x.Id),
                new CreateIndexOptions { Name = "ix_reservations_owner_status_start_id" }),
            new(keys.Ascending(x => x.AccountId).Ascending(x => x.Status).Ascending(x => x.EndUtc),
                new CreateIndexOptions { Name = "ix_reservations_owner_status_end" })
        ], ct);
    }
}
