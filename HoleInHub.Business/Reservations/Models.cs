namespace HoleInHub.Business.Reservations;

public sealed class SubmitReservationRequest
{
    public string? Email { get; set; }
    public BayParticipants[] Participants { get; set; } = [];
    public string Service { get; set; } = "Regular";
    public DateOnly Date { get; set; }
    public TimeOnly StartTime { get; set; }
    public int DurationMinutes { get; set; } = 60;
    public string[] ResourceIds { get; set; } = [];
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Phone { get; set; } = "";
    public int Attendees { get; set; } = 1;
    public string? JuniorRelationship { get; set; }
    public DateOnly? ContactBirthdate { get; set; }
    public string? ContactAddress { get; set; }
    public int? NonPlayerGuests { get; set; }
    public string? Notes { get; set; }
    public bool PrivacyAccepted { get; set; }
    public string IdempotencyKey { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ServiceEntryId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? QuoteKey { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ClassSessionId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FamilyLearnerInput[]? Learners { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FamilyGuardianInput[]? Guardians { get; set; }
}
public sealed record ResourceDto(string Id, string Name, string Service)
{
    public bool HasSavedBookingMedia { get; init; }
    public string[] BookingClips { get; init; } = [];
    public string? BookingCoverClip { get; init; }
    public bool HasSavedPresentation { get; init; }
    public string Location { get; init; } = "";
    public string Description { get; init; } = "";
    public string[] Images { get; init; } = [];
    public int MaxPlayers { get; init; } = Service == "VIP" ? 8 : 6;
    public int MaxTotalGuests { get; init; } = Service == "VIP" ? 10 : 8;
    public int? MaxNonPlayers { get; init; }
}
public sealed record AvailabilityDto(ResourceDto Resource, bool Available);
public sealed record ReservationDto(string Id, string Reference, string Service, string Status, DateTime StartUtc, DateTime EndUtc, DateTime ReviewDeadlineUtc, string[] ResourceIds, string FirstName, string LastName, string Phone, int Attendees, IReadOnlyList<ReservationHistoryDto> History, string Notes = "")
{
    public string? PackageId { get; init; }
    public PackageSeatView[] PackageSeats { get; init; } = [];
    public DateTime[] PackageDates { get; init; } = [];
    public bool NextClassReminderEnabled { get; init; }
    public bool NextClassReminderQueued { get; init; }
    public string? ClassSessionId { get; init; }
    public decimal? PricePerLearner { get; init; }
    public IReadOnlyList<FamilyLearnerDto> Learners { get; init; } = [];
    public IReadOnlyList<FamilyGuardianDto> Guardians { get; init; } = [];
    public string? RentalTitle { get; init; }
    public string? ServiceEntryId { get; init; }
    public bool IsUpcoming(DateTime nowUtc) => EndUtc > nowUtc && Status is "Pending" or "Confirmed" or "Checked-In";
    public long Revision { get; init; }
    public DateTime? CheckedInUtc { get; init; }
    public DateTime? CheckedOutUtc { get; init; }
    public int PolicyVersion { get; init; }
    public Dictionary<string, string> ResourceNames { get; init; } = [];
    public BayParticipants[] Participants { get; init; } = [];
    public int? NonPlayerGuests { get; init; }
    public string? PaymentReference { get; init; }
    public DateTime CreatedUtc { get; init; }
    public string PaymentStatus { get; init; } = "NotRequired";
    public string? BookingSource { get; init; }
    public decimal? RentalTotal { get; init; }
    public decimal? AgreedVipPrice => History.LastOrDefault(entry => entry.AgreedVipPrice.HasValue)?.AgreedVipPrice;
    public bool WasVipUpgrade => Service == "VIP" && (AgreedVipPrice.HasValue ||
        History.Any(entry => entry.Reason.StartsWith("Regular to VIP upgrade:", StringComparison.Ordinal)));
    public decimal? DepositAmount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public decimal? VerifiedPosDepositAmount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool StaffDepositPendingDelivery { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public decimal? VerifiedPosRefundAmount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public DateTime? RefundRecordedUtc { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? RefundReference { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool DemoDepositPaid { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal DateTime? CancelledUtc { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public DateTime? DemoRefundedUtc => DemoDepositPaid ? CancelledUtc : null;
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal? DisplayRefundAmount =>
        DemoRefundedUtc.HasValue ? DepositAmount : VerifiedPosRefundAmount;
    [System.Text.Json.Serialization.JsonIgnore] public DateTime? DisplayRefundUtc => DemoRefundedUtc ?? RefundRecordedUtc;
    [System.Text.Json.Serialization.JsonIgnore]
    public string DepositDisplayStatus =>
        DemoRefundedUtc.HasValue ? "DemoDepositRefunded" :
        DemoDepositPaid ? (Status == "No-show" ? "DemoDepositRetained" : "DemoDepositPaid") :
        VerifiedPosDepositAmount is not > 0 || PaymentStatus == "Refunded" ? PaymentStatus : Status switch
        {
            "Cancelled" => "RefundPending",
            "No-show" => "DepositRetained",
            _ => PaymentStatus
        };
    public DateTime? DepositDeadlineUtc { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool DemoDepositCheckout { get; init; }
    public string? CoachId { get; init; }
    public DateOnly? ContactBirthdate { get; init; }
    public int? ContactAge { get; init; }
    public string? ContactAddress { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? ContactEmail { get; init; }
    public string? CoachName { get; init; }
    public bool CoachConfirmed { get; init; }
    public bool CancellationRequested { get; init; }
    public ScheduleChangeDto? ScheduleChange { get; init; }
    public DateTime? ReviewStartsUtc { get; init; }
}
public sealed record ReservationHistoryDto(string Status, DateTime AtUtc, string Actor, string Reason = "")
{
    public decimal? AgreedVipPrice { get; init; }
    public AttendanceSnapshotDto? AttendanceBefore { get; init; }
    public AttendanceSnapshotDto? AttendanceAfter { get; init; }
}
public sealed record AttendanceSnapshotDto(string Status, DateTime StartUtc, DateTime EndUtc, DateTime? ArrivalUtc, DateTime? DepartureUtc);
public sealed class ReservationValidationException(string message, string? field = null, bool availabilityChanged = false,
    bool customerBookingLimit = false) : Exception(message)
{
    public string? Field { get; } = field;
    public bool AvailabilityChanged { get; } = availabilityChanged;
    public bool CustomerBookingLimit { get; } = customerBookingLimit;
}
public sealed class ReservationPolicy
{
    public bool PhilippineCoachSchedulesEnabled { get; set; }
    public bool SharedClassesEnabled { get; set; }
    public bool RequirePosSettlement { get; set; }
    public bool Approved { get; set; }
    public bool DurationsApproved { get; set; }
    public TimeSpan ReviewStart { get; set; }
    public TimeSpan ReviewEnd { get; set; }
    public int[] ReviewDays { get; set; } = []; public string[] StaffEmails { get; set; } = [];
    public string? StaffEmailOverride { get; set; }
    public string TestDepositOutcome { get; set; } = "success";
    public bool ReservationDepositsEnabled { get; set; }
    public bool StaffDepositReceiptsEnabled { get; set; }
    public bool PreviewDepositsEnabled { get; set; }
    public bool DemoDepositCheckoutEnabled { get; set; }
    public bool DemoPaymentsEnabled { get; set; }
    public bool HasReviewWindow => ReviewStart >= TimeSpan.Zero && ReviewEnd <= TimeSpan.FromDays(1) && ReviewEnd > ReviewStart &&
        ReviewDays.Any(day => day is >= 0 and <= 6 && ReviewEnd > TimeSpan.FromHours(ReservationRules.OpeningHour((DayOfWeek)day)));

    public void ValidateCoverage(DateTimeOffset now, int minutes = 30)
    {
        if (!Approved || !DurationsApproved || !HasReviewWindow || StaffEmails.Length == 0)
        {
            throw new ReservationValidationException("Online requests are unavailable until an approved staff review window and service policy apply. Please contact the venue.");
        }
    }
}
public static class ReservationRules
{
    public static int OpeningHour(DayOfWeek day) => day == DayOfWeek.Monday ? 11 : 10;

    public static TimeZoneInfo Manila { get; } = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
    public static (DateTime Start, DateTime End) PreviewInterval(DateOnly date, TimeOnly time, int duration, string service)
    {
        if (service is not ("Regular" or "VIP" or "PhilippineCoach" or "KpgaPro" or "KpgaGroup" or "WholeShop"))
        {
            throw new ReservationValidationException("Choose a listed experience.");
        }
        if (service == "KpgaPro" && date.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Thursday or DayOfWeek.Saturday))
        {
            throw new ReservationValidationException("KPGA pro coaching is available Tuesday, Thursday and Saturday.");
        }
        if (service == "KpgaGroup" && (date.DayOfWeek != DayOfWeek.Tuesday || time != new TimeOnly(15, 0) || duration != 60))
        {
            throw new ReservationValidationException("KPGA lessons run Tuesday, 3–4 PM.");
        }
        if (service == "WholeShop")
        {
            var opening = new TimeOnly(OpeningHour(date.DayOfWeek), 0);
            if (date == DateOnly.MaxValue || !((time == new TimeOnly(15, 0) && duration == 360) || (time == opening && duration == 1440 - opening.Hour * 60)))
            {
                throw new ReservationValidationException("Choose half day (3–9 PM) or whole day (opening–midnight).");
            }
            var local = date.ToDateTime(time, DateTimeKind.Unspecified);
            return (TimeZoneInfo.ConvertTimeToUtc(local, Manila), TimeZoneInfo.ConvertTimeToUtc(local.AddMinutes(duration), Manila));
        }
        return Interval(date, time, duration);
    }
    public static (DateTime Start, DateTime End) Interval(DateOnly date, TimeOnly time, int duration) { var local = date.ToDateTime(time, DateTimeKind.Unspecified); var opening = OpeningHour(date.DayOfWeek); if (date == DateOnly.MaxValue || duration < 30 || duration > 840 || duration % 30 != 0 || time.Ticks % TimeSpan.FromMinutes(30).Ticks != 0 || time.Hour < opening || local.AddMinutes(duration) > date.AddDays(1).ToDateTime(TimeOnly.MinValue)) { throw new ReservationValidationException("Choose at least 30 minutes in 30-minute increments within venue opening hours."); } return (TimeZoneInfo.ConvertTimeToUtc(local, Manila), TimeZoneInfo.ConvertTimeToUtc(local.AddMinutes(duration), Manila)); }
}


public sealed class BayParticipants
{
    public string ResourceId { get; set; } = "";
    public int Players { get; set; }
    public int NonPlayers { get; set; }
}

public static class BookingRules
{
    public static bool IsIndividualCoaching(string service) => service is "PhilippineCoach" or "KpgaPro";

    public static bool IsCoaching(string service) => service is "PhilippineCoach" or "KpgaPro" or "KpgaGroup";
    public static int ReviewMinutes(string service) => service == "Regular" ? 30 : 60;
    public static string ResourceService(string service) => service == "VIP" ? "VIP" : "Regular";
    public static bool AssignsSingleBay(string service, bool? customerSelectsBays) =>
        service != "WholeShop" && !(customerSelectsBays ?? service != "KpgaGroup");
    public const string WholeShopUnavailable = "The bays aren’t fully available for this whole-shop session. Choose another date or time.";
    public const string NoBaysAvailable = "No bays are available for this session. Choose another date or time.";
    public const string NoBayFitsGroup = "No available bay fits your group for this session. Choose another time or change the guest count.";
    public static void ValidateWindow(string service, DateTime startUtc, DateTimeOffset now)
    {
        ValidateLeadTime(service, startUtc, now);
    }
    public static void ValidateLeadTime(string service, DateTime startUtc, DateTimeOffset now)
    {
        var deadline = service == "WholeShop" ? now.UtcDateTime.AddMinutes(ReviewMinutes(service)) : ReviewClock.AddMinutes(now, ReviewMinutes(service));
        if (startUtc < deadline)
        {
            throw new ReservationValidationException($"Choose a start after the full {ReviewMinutes(service)}-minute review window. Staff review runs during operating hours.");
        }
    }
    public static void ValidateGuests(string service, IReadOnlyList<ResourceDto> bays, int guests)
    {
        var capacity = bays.Sum(bay => (long)bay.MaxTotalGuests);
        if (service == "KpgaGroup") { capacity = Math.Min(capacity, 8); }
        if (guests < 1 || guests > capacity)
        {
            throw new ReservationValidationException($"Enter between 1 and {capacity} guests, including non-players, for your selected bays.", nameof(SubmitReservationRequest.Attendees));
        }
    }
    public static BayParticipants[] AssignOverdueParticipants(IReadOnlyList<ResourceDto> bays, int attendees)
    {
        var remaining = attendees;
        var participants = new BayParticipants[bays.Count];
        for (var i = 0; i < bays.Count; i++)
        {
            var bay = bays[i];
            var players = Math.Min(remaining, Math.Min(bay.MaxPlayers, bay.MaxTotalGuests));
            participants[i] = new() { ResourceId = bay.Id, Players = players };
            remaining -= players;
        }
        for (var i = 0; i < bays.Count && remaining > 0; i++)
        {
            var bay = bays[i];
            var remainingBayCapacity = bay.MaxTotalGuests - participants[i].Players;
            var nonPlayers = Math.Min(remaining, Math.Min(bay.MaxNonPlayers ?? remainingBayCapacity, remainingBayCapacity));
            participants[i].NonPlayers = nonPlayers;
            remaining -= nonPlayers;
        }
        if (remaining > 0)
        {
            throw new ReservationValidationException("The selected bays cannot fit all guests within their player and non-player limits.");
        }
        return participants;
    }

    public static void ValidateParticipants(string service, IReadOnlyList<ResourceDto> bays, BayParticipants[] participants, bool allowEmptyBays = false)
    {
        if (participants.Length != bays.Count || participants.Select(x => x.ResourceId).Distinct().Count() != bays.Count ||
            bays.Any(bay => !participants.Any(p => p.ResourceId == bay.Id)))
        {
            throw new ReservationValidationException("Enter players and non-players for each selected bay.");
        }

        foreach (var bay in bays)
        {
            var p = participants.Single(p => p.ResourceId == bay.Id);
            var nonPlayerLimit = Math.Min(bay.MaxNonPlayers ?? bay.MaxTotalGuests, bay.MaxTotalGuests - Math.Max(0, p.Players));
            if (p.Players < (allowEmptyBays || service == "WholeShop" ? 0 : 1) || p.Players > bay.MaxPlayers || p.NonPlayers < 0 || p.NonPlayers > nonPlayerLimit)
            {
                throw new ReservationValidationException($"{bay.Name} allows up to {bay.MaxPlayers} players and {bay.MaxTotalGuests} total guests, with up to {Math.Max(0, nonPlayerLimit)} non-players at the entered player count.");
            }
        }
        if (!participants.Any(x => x.Players > 0))
        {
            throw new ReservationValidationException("Include at least one player.");
        }

        if (service == "KpgaGroup" && participants.Sum(x => (long)x.Players + x.NonPlayers) > 8)
        {
            throw new ReservationValidationException("The lesson program allows up to eight participants.");
        }
    }
    public static decimal DemoRentalTotal(DateOnly date, int duration)
    {
        var weekend = date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday;
        return duration == 360 ? (weekend ? 50000m : 40000m) : (weekend ? 80000m : 60000m);
    }
}

public sealed record RentalQuoteDto(decimal RentalTotal, decimal DepositAmount, string Currency = "PHP", bool Demo = true);

public sealed record ReservationContactDto(string FirstName, string LastName, string Phone);
public sealed record GuestBookingDraftDto(string Email, string ProtectedDraft, bool Verified, DateTime ExpiresUtc, DateTime ResendAfterUtc);

