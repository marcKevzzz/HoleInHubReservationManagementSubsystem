using System.Linq.Expressions;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed record ReservationBatchCursor(DateTime SortUtc, string Id);

public sealed partial class ReservationPersistence
{
    public Task<List<ReservationRecord>> UpcomingRemindersAsync(DateTime now, ReservationBatchCursor? after, CancellationToken ct) =>
        ReadNotificationBatchAsync(Builders<ReservationRecord>.Filter.Where(x => x.Status == "Confirmed"
            && x.CheckedInUtc == null && !x.CancellationRequested && x.PackageId == null && x.Email != ""
            && x.StartUtc > now && x.StartUtc <= now.AddMinutes(15)), x => x.StartUtc, after, ct);

    public Task<List<ReservationRecord>> PendingReviewAlertsAsync(DateTime now, ReservationBatchCursor? after, CancellationToken ct)
    {
        var filter = Builders<ReservationRecord>.Filter;
        var eligible = filter.Where(x => x.Status == "Pending" && x.ReviewDeadlineUtc > now && x.StartUtc > now
            && (x.DepositDeadlineUtc == null || x.PaymentStatus != "AwaitingDeposit")
            && (x.Service != "WholeShop" || x.PolicyVersion >= 1));
        var due = filter.AnyLte(x => x.ReviewAlertsUtc!, now) |
            filter.Where(x => x.ReviewAlertsUtc == null && x.CreatedUtc <= now.AddMinutes(-15));
        return ReadNotificationBatchAsync(eligible & due, x => x.ReviewDeadlineUtc, after, ct);
    }

    private Task<List<ReservationRecord>> ReadNotificationBatchAsync(FilterDefinition<ReservationRecord> query,
        Expression<Func<ReservationRecord, DateTime>> sortBy, ReservationBatchCursor? after, CancellationToken ct)
    {
        if (after is not null)
        {
            var filter = Builders<ReservationRecord>.Filter;
            query &= filter.Gt(sortBy, after.SortUtc) | (filter.Eq(sortBy, after.SortUtc) & filter.Gt(x => x.Id, after.Id));
        }
        var order = Builders<ReservationRecord>.Sort.Ascending(new ExpressionFieldDefinition<ReservationRecord>(sortBy)).Ascending(x => x.Id);
        return Reservations.Find(query).Sort(order).Limit(LifecycleBatchSize).ToListAsync(ct);
    }
}
