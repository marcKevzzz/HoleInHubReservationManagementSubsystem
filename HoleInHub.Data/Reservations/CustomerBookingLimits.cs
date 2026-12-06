using System.Security.Cryptography;
using System.Text;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed class CustomerBookingLimits
{
    public const int MaximumActive = 3;
    public bool Enabled { get; set; }

    internal static string KeyFor(string email) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())));
}

public sealed partial class ReservationPersistence
{
    // Call after contending on the catalog allocation guard, in the transaction writing the hold.
    private async Task EnsureCustomerBookingLimitsAsync(IClientSessionHandle session, ReservationRecord booking,
        DateTime now, CancellationToken ct, bool addingHold = false)
    {
        if (bookingLimits?.Value.Enabled != true || booking.BookingCustomerKey is null || booking.EndUtc <= now
            || booking.ClassSessionId is not null || booking.PackageId is not null) { return; }

        var active = HoldingCapacity(now) & Builders<ReservationRecord>.Filter.Where(x =>
            x.BookingCustomerKey == booking.BookingCustomerKey && x.Id != booking.Id && x.EndUtc > now
            && x.ClassSessionId == null && x.PackageId == null);
        if (await Reservations.Find(session, active & Builders<ReservationRecord>.Filter.Where(x =>
            x.StartUtc < booking.EndUtc && x.EndUtc > booking.StartUtc)).AnyAsync(ct))
        {
            throw new AllocationConflictException(
                "This time overlaps one of your active reservations. Choose a different time.", customerBookingLimit: true);
        }
        if (addingHold && await Reservations.CountDocumentsAsync(session, active,
            new CountOptions { Limit = CustomerBookingLimits.MaximumActive }, ct) >= CustomerBookingLimits.MaximumActive)
        {
            throw new AllocationConflictException(
                "You already have 3 active reservations. Cancel an eligible reservation or book again after one ends.",
                customerBookingLimit: true);
        }
    }
}
