using HoleInHub.Data.Reservations;
using MongoDB.Driver;

namespace HoleInHub.Data.Migrations.Definitions;

public sealed class Migration_034_BookingMedia : IMongoMigration
{
    public string MigrationId => "034_BookingMedia";
    public string Description => "Preserve the shipped bay clips and poster assignments";
    public string CalculateChecksum() => MongoMigrationChecksum.Compute("034_BookingMedia:v1:shipped-bay-clips");

    public async Task UpAsync(IMongoDatabase database, CancellationToken ct)
    {
        var resources = database.GetCollection<ResourceRecord>("resources");
        foreach (var (ids, prefix) in new (string[], string)[]
        {
            (["bay-2", "bay-3", "bay-4"], "bays-1-2-3"),
            (["bay-5", "bay-6"], "bays-4-5"),
            (["vip-7", "vip-8"], "vip")
        })
        {
            var first = prefix + "-a";
            var filter = Builders<ResourceRecord>.Filter.In(bay => bay.Id, ids)
                & Builders<ResourceRecord>.Filter.Eq(bay => bay.BookingClips, null);
            var withPhotos = Builders<ResourceRecord>.Filter.Exists("Images.0");
            var videos = Builders<ResourceRecord>.Update
                .Set(bay => bay.BookingClips, [first, prefix + "-b"])
                .Inc(bay => bay.Revision, 1);
            await resources.UpdateManyAsync(filter & withPhotos, videos, cancellationToken: ct);
            await resources.UpdateManyAsync(filter & !withPhotos, videos.Set(bay => bay.BookingCoverClip, first), cancellationToken: ct);
        }
    }
}
