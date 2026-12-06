using MongoDB.Bson;
using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed partial class ReservationPersistence
{
    public async Task RequestScheduleChangeAsync(string id, long revision, ScheduleChangeRecord proposal, string actor,
        Func<ReservationRecord, bool> eligible, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        ct = timeout.Token;
        using var session = await context.Client.StartSessionAsync(cancellationToken: ct);
        await session.WithTransactionAsync(async (s, token) =>
        {
            var booking = await Reservations.Find(s, x => x.Id == id).FirstOrDefaultAsync(token)
                ?? throw new AllocationConflictException("This booking is no longer available.");
            await GuardAsync(s, booking, token);
            var prior = booking.History.FirstOrDefault(x => x.CommandId == proposal.Id);
            if (prior is not null)
            {
                if (prior.CommandHash != proposal.PayloadHash) { throw new AllocationConflictException("This form was already submitted with different details. Reload the booking."); }
                return true;
            }
            if (booking.Revision != revision || !eligible(booking) || booking.ScheduleChange?.Status == "Pending")
            {
                throw new AllocationConflictException("The booking changed or already has a request. Reload its latest details.");
            }
            proposal.BaseRevision = revision + 1;
            proposal.OriginalStartUtc = booking.StartUtc;
            proposal.OriginalEndUtc = booking.EndUtc;
            proposal.OriginalResourceIds = booking.ResourceIds;
            if (proposal.ResourceIds.Length == 0)
            {
                proposal.ResourceIds = booking.ResourceIds;
                proposal.ResourceNames = booking.ResourceNames;
            }
            var update = Builders<ReservationRecord>.Update.Set(x => x.ScheduleChange, proposal).Inc(x => x.Revision, 1)
                .Push(x => x.History, new HistoryRecord
                {
                    EventType = "ScheduleChangeRequested",
                    Status = proposal.Details is null ? "Schedule change requested" : "Reservation change requested",
                    ReservationStatus = booking.Status,
                    Actor = actor,
                    AtUtc = proposal.RequestedUtc,
                    Reason = proposal.Reason,
                    ScheduleChange = proposal,
                    CommandId = proposal.Id,
                    CommandHash = proposal.PayloadHash
                });
            await Reservations.UpdateOneAsync(s, Builders<ReservationRecord>.Filter.Eq(x => x.Id, id) & AtRevision(revision), update, cancellationToken: token);
            return true;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
    }

    public async Task<(string Reference, DateTime StartUtc, DateTime EndUtc)> DecideScheduleChangeAsync(string id, string proposalId, long revision, bool approve,
        string[] resources, string actor, string reason, DateTime now, CancellationToken ct, ScheduleChangeRecord? directMove = null,
        bool vipUpgrade = false, Action<ReservationRecord, IReadOnlyList<ResourceRecord>>? validateCapacity = null,
        Action<ReservationRecord, HoleInHub.Data.Services.ServiceCatalogRecord?>? validateSession = null, bool requireCoach = false,
        decimal? agreedVipPrice = null, bool confirmCoach = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var session = await context.Client.StartSessionAsync(cancellationToken: timeout.Token);
        return await session.WithTransactionAsync(async (s, token) =>
        {
            var booking = await Reservations.Find(s, x => x.Id == id).FirstOrDefaultAsync(token)
                ?? throw new AllocationConflictException("This booking is no longer available.");
            var prior = booking.History.FirstOrDefault(entry => entry.CommandId == proposalId);
            if (booking.ClassSessionId != null && (approve || directMove != null)) { throw new AllocationConflictException("A family enrollment follows its published class time."); }
            if (directMove is not null && prior is not null)
            {
                if (prior.CommandHash != directMove.PayloadHash) { throw new AllocationConflictException("This move was submitted with different details. Reload the schedule."); }
                return (booking.Reference, booking.StartUtc, booking.EndUtc);
            }
            if (directMove is not null && booking.ScheduleChange?.Status == "Pending")
            {
                throw new AllocationConflictException("This booking has a pending change. Open its details to review it.");
            }
            var proposal = directMove is null ? booking.ScheduleChange : new ScheduleChangeRecord
            {
                Id = directMove.Id,
                PayloadHash = directMove.PayloadHash,
                RequestedUtc = now,
                StartUtc = directMove.StartUtc,
                EndUtc = directMove.EndUtc,
                Reason = reason,
                BaseRevision = revision,
                OriginalStartUtc = booking.StartUtc,
                OriginalEndUtc = booking.EndUtc,
                OriginalResourceIds = booking.ResourceIds,
                ResourceIds = booking.ResourceIds,
                ResourceNames = booking.ResourceNames
            };
            if (proposal is null || proposal.Id != proposalId || proposal.Status != "Pending")
            {
                throw new AllocationConflictException("This request was already decided or replaced. Reload the booking.");
            }
            // Every allocation writer takes the catalog guard before resource/date guards.
            var guards = context.Database.GetCollection<BsonDocument>("allocation_guards");
            await guards.UpdateOneAsync(s, new BsonDocument("_id", "catalog"), new BsonDocument("$inc", new BsonDocument("version", 1)),
                new UpdateOptions { IsUpsert = true }, token);
            if (booking.Revision != revision)
            {
                throw new AllocationConflictException("Another staff member updated this booking. Reload before deciding.");
            }
            var details = proposal.Details;
            if (approve)
            {
                if (proposal.BaseRevision != revision || booking.Status != "Confirmed" || booking.CancellationRequested
                    || (booking.Service is not ("Regular" or "VIP") && !((booking.Service is "PhilippineCoach" or "KpgaPro") && (requireCoach || booking.CoachId != null))) || now >= booking.StartUtc || now >= proposal.StartUtc)
                {
                    throw new AllocationConflictException("The booking is no longer eligible for this change. Decline the request or reload its latest details.");
                }
                if (vipUpgrade && (directMove is null || booking.Service != "Regular" || booking.ResourceIds.Length != 1))
                { throw new AllocationConflictException("Only a confirmed single-bay Regular move can upgrade to VIP."); }
                var destinationService = details?.Service ?? (vipUpgrade ? "VIP" : booking.Service);
                var sameService = details is null || destinationService == booking.Service && details.ServiceEntryId == booking.ServiceEntryId;
                var sameTime = proposal.StartUtc == booking.StartUtc && proposal.EndUtc == booking.EndUtc;
                var sameBays = resources.ToHashSet().SetEquals(booking.ResourceIds);
                var contactOnly = details is not null && sameService && sameTime && sameBays
                    && details.Attendees == booking.Attendees && details.NonPlayerGuests == booking.NonPlayerGuests;
                if (details is not null && !resources.ToHashSet().SetEquals(proposal.ResourceIds))
                { throw new AllocationConflictException("Approve the requested bays or decline this reservation change."); }
                if (details is not null)
                {
                    if (destinationService is "PhilippineCoach" or "KpgaPro" && (!sameService || !sameTime || !booking.CoachConfirmed) && !confirmCoach)
                    { throw new AllocationConflictException("Confirm coach availability before approving this reservation change."); }
                    if (!sameService || !sameTime)
                    {
                        booking.CoachId = sameService ? booking.CoachId : null;
                        if (!sameService) { booking.CoachName = null; }
                        booking.CoachConfirmed = false;
                    }
                    if (destinationService is "PhilippineCoach" or "KpgaPro" && confirmCoach) { booking.CoachConfirmed = true; }
                    booking.ServiceEntryId = details.ServiceEntryId;
                    booking.RentalTitle = details.ServiceTitle;
                    booking.ServiceRevision = details.ServiceRevision;
                    booking.RentalTotal = details.Total;
                    booking.FirstName = details.FirstName;
                    booking.LastName = details.LastName;
                    booking.Phone = details.Phone;
                    booking.Email = details.Email;
                    if (booking.ContactBirthdate != details.ContactBirthdate) { booking.ContactAge = null; }
                    booking.ContactBirthdate = details.ContactBirthdate;
                    booking.ContactAddress = details.ContactAddress;
                    if (!sameService || !sameBays || details.Attendees != booking.Attendees || details.NonPlayerGuests != booking.NonPlayerGuests)
                    { booking.Participants = []; }
                    booking.Attendees = details.Attendees;
                    booking.NonPlayerGuests = details.NonPlayerGuests;
                    booking.Notes = details.Notes;
                }
                booking.Service = destinationService;
                if (vipUpgrade) { booking.ServiceEntryId = null; }
                if (!contactOnly)
                {
                    var service = await ReadAllocationServiceAsync(s, booking, token);
                    if (details is not null && (!sameService && service is not { Active: true, Deleted: false }
                        || details.ServiceRevision != service?.Revision))
                    { throw new AllocationConflictException("The requested service or price changed. Ask the customer to review a new request."); }
                    var bayType = destinationService == "VIP" ? "VIP" : "Regular";
                    var catalog = (await Resources.Find(s, x => x.Active).ToListAsync(token))
                        .Where(bay => service?.AllowedBayIds?.Contains(bay.Id) ?? bay.Service == bayType).ToArray();
                    if ((details is null && resources.Length != booking.ResourceIds.Length) || resources.Distinct().Count() != resources.Length
                        || resources.Any(resource => !catalog.Any(bay => bay.Id == resource)))
                    {
                        throw new AllocationConflictException("Choose the same number of active bays for this service.");
                    }
                    if (details is null && directMove is null && proposal.StartUtc == booking.StartUtc && proposal.EndUtc == booking.EndUtc
                        && resources.All(booking.ResourceIds.Contains))
                    {
                        throw new AllocationConflictException("Choose a different bay or decline this request.");
                    }
                    var oldDay = TimeZoneInfo.ConvertTimeFromUtc(booking.StartUtc, TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila")).ToString("yyyy-MM-dd");
                    var newDay = TimeZoneInfo.ConvertTimeFromUtc(proposal.StartUtc, TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila")).ToString("yyyy-MM-dd");
                    var keys = booking.ResourceIds.Select(resource => $"{resource}:{oldDay}")
                        .Concat(resources.Select(resource => $"{resource}:{newDay}")).Distinct().Order();
                    foreach (var key in keys)
                    {
                        await guards.UpdateOneAsync(s, new BsonDocument("_id", key), new BsonDocument("$inc", new BsonDocument("version", 1)),
                            new UpdateOptions { IsUpsert = true }, token);
                    }
                    var intervalChanged = booking.StartUtc != proposal.StartUtc || booking.EndUtc != proposal.EndUtc;
                    booking.StartUtc = proposal.StartUtc;
                    booking.EndUtc = proposal.EndUtc;
                    if (intervalChanged) { await EnsureCustomerBookingLimitsAsync(s, booking, now, token); }
                    validateSession?.Invoke(booking, service);
                    if (booking.Service is "PhilippineCoach" or "KpgaPro" && (details is null || requireCoach || booking.CoachId is not null))
                    { await ClaimCoachAsync(s, booking, booking.CoachId, now, token); }
                    if (details is null && directMove is null)
                    {
                        var replacements = new Queue<string>(resources.Except(proposal.OriginalResourceIds).Order(StringComparer.Ordinal));
                        resources = proposal.OriginalResourceIds.Select(id => resources.Contains(id) ? id : replacements.Dequeue()).ToArray();
                    }
                    booking.ResourceIds = resources;
                    var selected = catalog.Where(bay => resources.Contains(bay.Id)).ToArray();
                    booking.ResourceNames = selected.ToDictionary(bay => bay.Id, bay => bay.Name);
                    if (details is null && booking.Participants.Length > 0)
                    {
                        foreach (var participant in booking.Participants)
                        {
                            var index = Array.IndexOf(proposal.OriginalResourceIds, participant.ResourceId);
                            if (index < 0) { throw new AllocationConflictException("The recorded guest breakdown no longer matches the original bays."); }
                            participant.ResourceId = resources[index];
                        }
                    }
                    validateCapacity?.Invoke(booking, selected);
                    if (await HasReviewConflictAsync(booking, token, s, now))
                    {
                        throw new AllocationConflictException("The proposed bays are unavailable. The original booking is unchanged.");
                    }
                    proposal.ResourceIds = resources;
                    proposal.ResourceNames = booking.ResourceNames;
                }
            }
            proposal.Status = approve ? "Approved" : "Declined";
            proposal.DecidedUtc = now;
            var update = Builders<ReservationRecord>.Update.Set(x => x.ScheduleChange, proposal).Inc(x => x.Revision, 1)
                .Push(x => x.History, new HistoryRecord
                {
                    EventType = approve ? "ScheduleChangeApproved" : "ScheduleChangeDeclined",
                    Status = details is null ? (approve ? "Schedule change approved" : "Schedule change declined")
                        : (approve ? "Reservation change approved" : "Reservation change declined"),
                    ReservationStatus = booking.Status,
                    AtUtc = now,
                    Actor = actor,
                    Reason = reason,
                    ScheduleChange = proposal,
                    AgreedVipPrice = vipUpgrade ? agreedVipPrice : null,
                    CommandId = directMove?.Id,
                    CommandHash = directMove?.PayloadHash
                });
            if (approve)
            {
                if (details is null && booking.CoachId != null) { update = update.Set(x => x.CoachId, booking.CoachId).Set(x => x.CoachName, booking.CoachName); }
                update = update.Set(x => x.Service, booking.Service).Set(x => x.ServiceEntryId, booking.ServiceEntryId)
                    .Set(x => x.StartUtc, booking.StartUtc).Set(x => x.EndUtc, booking.EndUtc)
                    .Set(x => x.ResourceIds, booking.ResourceIds).Set(x => x.ResourceNames, booking.ResourceNames);
                if (details is not null)
                {
                    update = update.Set(x => x.FirstName, booking.FirstName).Set(x => x.LastName, booking.LastName)
                        .Set(x => x.Phone, booking.Phone).Set(x => x.Email, booking.Email)
                        .Set(x => x.ContactBirthdate, booking.ContactBirthdate).Set(x => x.ContactAge, booking.ContactAge)
                        .Set(x => x.ContactAddress, booking.ContactAddress).Set(x => x.Notes, booking.Notes)
                        .Set(x => x.Attendees, booking.Attendees).Set(x => x.NonPlayerGuests, booking.NonPlayerGuests)
                        .Set(x => x.CoachConfirmed, booking.CoachConfirmed)
                        .Set(x => x.RentalTitle, booking.RentalTitle).Set(x => x.ServiceRevision, booking.ServiceRevision).Set(x => x.RentalTotal, booking.RentalTotal);
                    update = booking.CoachId is null ? update.Unset(x => x.CoachId).Unset(x => x.CoachName)
                        : update.Set(x => x.CoachId, booking.CoachId).Set(x => x.CoachName, booking.CoachName);
                }
                if (details is not null || booking.Participants.Length > 0)
                {
                    update = update.Set(x => x.Participants, booking.Participants);
                }
            }
            await Reservations.UpdateOneAsync(s, Builders<ReservationRecord>.Filter.Eq(x => x.Id, id) & AtRevision(revision), update, cancellationToken: token);
            await NotifyAsync(s, booking, $"change:{proposal.Id}:{proposal.Status}", details is null ? (approve ? "Schedule change approved" : "Schedule change declined")
                : (approve ? "Reservation change approved" : "Reservation change declined"), token);
            return (booking.Reference, booking.StartUtc, booking.EndUtc);
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), timeout.Token);
    }
}
