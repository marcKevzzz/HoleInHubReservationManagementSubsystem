using HoleInHub.Data.Context;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
namespace HoleInHub.Data.Services;

public sealed class ServiceImageRecord
{
    [BsonId] public string Id { get; set; } = "";
    [BsonElement("service_image_id")] public string ServiceImageId => BusinessIdentifier.Format("IMG", Id);
    public string ContentType { get; set; } = "";
    [BsonIgnoreIfNull] public string? FileName { get; set; }
    public byte[] Content { get; set; } = [];
}
public sealed partial class ServiceCatalogPersistence
{
    private IMongoCollection<ServiceCatalogRecord> Catalog => context.Database.GetCollection<ServiceCatalogRecord>("service_catalog");
    public async Task<IReadOnlyList<ServiceCatalogRecord>> GetAllAsync(CancellationToken ct) =>
        await Catalog.Find(x => !x.Deleted).SortBy(x => x.Order).ThenBy(x => x.Id).ToListAsync(ct);
    public Task<ServiceCatalogRecord?> GetAsync(string id, CancellationToken ct) =>
        Catalog.Find(x => x.Id == id && !x.Deleted).FirstOrDefaultAsync(ct)!;
    public Task<ServiceImageRecord?> ImageAsync(string id, CancellationToken ct) =>
        context.Database.GetCollection<ServiceImageRecord>("service_images").Find(x => x.Id == id).FirstOrDefaultAsync(ct)!;
    public async Task<Dictionary<string, string?>> MediaNamesAsync(string[] ids, CancellationToken ct) =>
        (await context.Database.GetCollection<ServiceImageRecord>("service_images").Find(Builders<ServiceImageRecord>.Filter.In(x => x.Id, ids))
            .Project(x => new { x.Id, x.FileName }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.FileName);

    internal static async Task StoreImagesAsync(IMongoDbContext context, IClientSessionHandle session, IReadOnlyList<ServiceImageRecord> images, CancellationToken ct)
    {
        foreach (var image in images)
        {
            await context.Database.GetCollection<ServiceImageRecord>("service_images")
                .ReplaceOneAsync(session, x => x.Id == image.Id, image, new ReplaceOptions { IsUpsert = true }, ct);
        }
    }

    public async Task SaveAsync(ServiceCatalogRecord record, long revision, bool create,
        IReadOnlyList<ServiceImageRecord> images, CancellationToken ct,
        Action<IReadOnlyList<HoleInHub.Data.Reservations.ReservationRecord>>? checkImpacts = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var session = await context.Client.StartSessionAsync(cancellationToken: timeout.Token);
        await session.WithTransactionAsync(async (s, token) =>
        {
            await LockCatalogAsync(s, token);
            var prior = await Catalog.Find(s, x => x.Id == record.Id).FirstOrDefaultAsync(token);
            if (prior?.CommandId == record.CommandId)
            {
                if (prior.CommandHash != record.CommandHash)
                {
                    throw new InvalidOperationException("This action was already saved with different details. Reload the service.");
                }

                return true;
            }
            if (create ? prior is not null : prior is null || prior.Deleted || prior.Revision != revision)
            {
                throw new InvalidOperationException("This service changed. Reload its latest details before saving.");
            }

            if (!string.IsNullOrEmpty(record.BookingTypeName))
            {
                record.BookingTypeName = await FindTypeNameAsync(s, record.BookingTypeName, token)
                    ?? throw new InvalidOperationException("This service type is unavailable. Reload and select a saved type.");
            }

            if (record.CoachIds is { Length: > 0 } coachIds)
            {
                var known = await context.Database.GetCollection<HoleInHub.Data.Reservations.CoachRecord>("coaches")
                    .Find(s, coach => Enumerable.Contains(coachIds, coach.Id)).CountDocumentsAsync(token);
                if (known != coachIds.Length) { throw new InvalidOperationException("A selected coach no longer exists. Reload the service and choose again."); }
            }

            if (record.AllowedBayIds is { } bayIds)
            {
                var bays = await context.Database.GetCollection<HoleInHub.Data.Reservations.ResourceRecord>("resources")
                    .Find(s, bay => Enumerable.Contains(bayIds, bay.Id) && (bay.Service == "Regular" || bay.Service == "VIP")).ToListAsync(token);
                if (bays.Count != bayIds.Length || !bays.Any(bay => bay.Active) && record.Active)
                { throw new InvalidOperationException("Choose existing bays and include an active bay before publishing."); }
                if (record.Pricing?.VipBayRate is not null && new[] { "Regular", "VIP" }.Any(type => !bays.Any(bay => bay.Active && bay.Service == type)))
                { throw new InvalidOperationException("Combined bay pricing requires at least one active Regular bay and one active VIP bay."); }

                if (record.BookingService == "KpgaGroup" && prior is not null)
                {
                    var now = record.UpdatedUtc ?? DateTime.UtcNow;
                    var classes = await context.Database.GetCollection<HoleInHub.Data.Reservations.ClassSessionRecord>("class_sessions")
                        .Find(s, item => item.ServiceEntryId == record.Id && item.EndUtc > now && item.State != "Released")
                        .Project(item => item.ResourceIds).ToListAsync(token);
                    if (classes.Any(ids => ids.Any(id => !bayIds.Contains(id))))
                    { throw new InvalidOperationException("Reassign upcoming class dates before removing their bays from this service."); }
                }
            }

            if (prior is not null && record.CoachIds is { } eligible)
            {
                var now = record.UpdatedUtc ?? DateTime.UtcNow;
                var bookings = await context.Database.GetCollection<HoleInHub.Data.Reservations.ReservationRecord>("reservations")
                    .Find(s, x => (x.ServiceEntryId == record.Id || x.ServiceEntryId == null && x.Service == record.Id)
                        && x.EndUtc > now && x.CoachId != null && !Enumerable.Contains(eligible, x.CoachId)
                        && (x.Status == "Confirmed" || x.Status == "Checked-In" || x.Status == "Pending" && x.ReviewDeadlineUtc > now)).AnyAsync(token);
                var classes = await context.Database.GetCollection<HoleInHub.Data.Reservations.ClassSessionRecord>("class_sessions")
                    .Find(s, x => x.ServiceEntryId == record.Id && x.EndUtc > now && x.State != "Released"
                        && x.CoachId != null && !Enumerable.Contains(eligible, x.CoachId)).AnyAsync(token);
                if (bookings || classes)
                { throw new InvalidOperationException("Reassign upcoming lessons before removing their coach from this service."); }
            }

            if (record.Active && SeasonalRental.IsPackage(record.Id))
            {
                var resources = await context.Database.GetCollection<HoleInHub.Data.Reservations.ResourceRecord>("resources")
                    .Find(s, bay => bay.Active).Project(bay => bay.Service).ToListAsync(token);
                var count = resources.Count(service => SeasonalRental.Includes(record.Id, service));
                if (count == 0 || record.Id == SeasonalRental.Vip && count != 2)
                { throw new InvalidOperationException("Activate the included bays before publishing this rental."); }
            }

            if (prior is not null && checkImpacts is not null)
            {
                var now = record.UpdatedUtc ?? DateTime.UtcNow;
                var bookings = await context.Database.GetCollection<HoleInHub.Data.Reservations.ReservationRecord>("reservations")
                    .Find(s, booking => (booking.ServiceEntryId == prior.Id ||
                        booking.ServiceEntryId == null && prior.Id == booking.Service) &&
                        booking.StartUtc > now && (booking.Status == "Pending" || booking.Status == "Confirmed"))
                    .ToListAsync(token);
                checkImpacts(bookings);
            }

            await StoreImagesAsync(context, s, images, token);
            record.Revision = (prior?.Revision ?? -1) + 1;
            if (create)
            {
                await Catalog.InsertOneAsync(s, record, cancellationToken: token);
            }
            else
            {
                await Catalog.ReplaceOneAsync(s, x => x.Id == record.Id, record, cancellationToken: token);
            }

            return true;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), timeout.Token);
    }
}
