using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed record CoachRolloutCommitment(string Id, string Reference, string OfferingId, string? CoachId,
    DateTime StartUtc, DateTime EndUtc, bool IsClass, bool Overdue);

public sealed partial class ReservationPersistence
{
    public async Task<IReadOnlyList<CoachRolloutCommitment>> ReadCoachRolloutCommitmentsAsync(DateTime now, CancellationToken ct)
    {
        var bookings = Reservations.Find(x => x.EndUtc > now && x.ClassSessionId == null
            && (x.Service == "PhilippineCoach" || x.Service == "KpgaPro")
            && (x.Status == "Checked-In" || x.Status == "Confirmed" || x.Status == "Pending" && x.StartUtc > now))
            .Project(x => new { x.Id, x.ReservationId, x.ServiceEntryId, x.Service, x.CoachId, x.StartUtc, x.EndUtc, x.Status, x.ReviewDeadlineUtc })
            .ToListAsync(ct);
        var classes = Classes.Find(x => x.EndUtc > now && x.State != "Released")
            .Project(x => new { x.Id, x.ServiceEntryId, x.CoachId, x.StartUtc, x.EndUtc }).ToListAsync(ct);
        await Task.WhenAll(bookings, classes);
        return (await bookings).Select(x => new CoachRolloutCommitment(x.Id, x.ReservationId, x.ServiceEntryId ?? x.Service,
                x.CoachId, x.StartUtc, x.EndUtc, false, x.Status == "Pending" && x.ReviewDeadlineUtc <= now))
            .Concat((await classes).Select(x => new CoachRolloutCommitment(BusinessIdentifier.Format("CLS", x.Id),
                BusinessIdentifier.Format("CLS", x.Id), x.ServiceEntryId, x.CoachId, x.StartUtc, x.EndUtc, true, false))).ToArray();
    }
}
