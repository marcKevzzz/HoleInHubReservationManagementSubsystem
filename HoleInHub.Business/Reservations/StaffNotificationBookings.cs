namespace HoleInHub.Business.Reservations;

public sealed record StaffNotificationBooking(string Reference, bool NeedsApproval, bool NeedsCancellationReview);

public sealed partial class ReservationService
{
    public async Task<IReadOnlyDictionary<string, StaffNotificationBooking>> GetStaffNotificationBookingsAsync(string[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) { return new Dictionary<string, StaffNotificationBooking>(); }
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var records = await persistence.NotificationBookingsAsync(ids, ct);
        return records.ToDictionary(row => row.Id, row => new StaffNotificationBooking(row.Reference,
            row.Status == "Pending" && row.StartUtc > now && !row.CancellationRequested
            && row.Service != "WholeShop" && row.PaymentStatus != "AwaitingDeposit",
            row.CancellationRequested && row.Status is ("Pending" or "Confirmed")));
    }
}
