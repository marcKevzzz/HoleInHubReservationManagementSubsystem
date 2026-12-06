using MongoDB.Bson.Serialization.Attributes;

namespace HoleInHub.Data.Reservations;

public sealed class ResourceRecord
{
    public bool Active { get; set; } = true;
    [BsonId] public string Id { get; set; } = "";
    [BsonElement("resource_id")] public string ResourceId => Id;
    public string Name { get; set; } = "";
    public string Service { get; set; } = "Regular";
    [BsonIgnoreIfNull] public string? Location { get; set; }
    [BsonIgnoreIfNull] public string? Description { get; set; }
    [BsonIgnoreIfNull] public string[]? Images { get; set; }
    [BsonIgnoreIfNull] public string[]? BookingClips { get; set; }
    [BsonIgnoreIfNull] public string? BookingCoverClip { get; set; }
    [BsonIgnoreIfNull] public int? MaxPlayers { get; set; }
    [BsonIgnoreIfNull] public int? MaxTotalGuests { get; set; }
    [BsonIgnoreIfNull] public int? MaxNonPlayers { get; set; }
    [BsonIgnoreIfDefault] public long Revision { get; set; }
}

public sealed record PosSettlement(string ReservationId, string BillReference, DateTime VerifiedUtc,
    [property: BsonIgnoreIfNull] string? EventId = null, [property: BsonIgnoreIfNull] string? ConfirmedByKeyId = null);

public sealed class ReservationRecord
{
    [BsonIgnoreIfNull] public PackageSeat[]? PackageSeats { get; set; }
    [BsonElement("package_id"), BsonIgnoreIfNull] public string? PackageId { get; set; }
    [BsonIgnoreIfNull] public ClassSessionRecord[]? PackageDates { get; set; }
    [BsonIgnoreIfNull] public string? NextClassReminderBase { get; set; }
    [BsonIgnoreIfDefault] public bool NextClassReminderQueued { get; set; }
    [BsonElement("class_session_id"), BsonIgnoreIfNull] public string? ClassSessionId { get; set; }
    [BsonIgnoreIfNull] public ClassLearnerRecord[]? Learners { get; set; }
    [BsonIgnoreIfNull] public ClassGuardianRecord[]? Guardians { get; set; }
    [BsonIgnoreIfNull] public decimal? PricePerLearner { get; set; }
    public long Revision { get; set; }
    [BsonIgnoreIfNull] public PosSettlement? FinalSettlement { get; set; }
    [BsonIgnoreIfNull] public DateTime? CheckoutCompletedUtc { get; set; }
    [BsonIgnoreIfNull] public string? RentalTitle { get; set; }
    [BsonIgnoreIfNull] public string? ServiceEntryId { get; set; }
    [BsonIgnoreIfNull] public long? ServiceRevision { get; set; }
    [BsonIgnoreIfNull] public DateTime? CheckedInUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? CheckedOutUtc { get; set; }
    public int PolicyVersion { get; set; }
    [BsonElement("GuestSessionHash")] public string? EmailVerificationId { get; set; }
    [BsonIgnoreIfNull] public string? CustomerAccountId { get; set; }
    [BsonIgnoreIfNull] public string? BookingCustomerKey { get; set; }
    public string? AccessTokenHash { get; set; }
    public Dictionary<string, string> ResourceNames { get; set; } = [];
    public ParticipantRecord[] Participants { get; set; } = [];
    public string PaymentStatus { get; set; } = "NotRequired";
    public string? PaymentReference { get; set; }
    [BsonIgnoreIfNull] public PosDeposit? PosDeposit { get; set; }
    [BsonIgnoreIfNull] public PosDeposit? PosDepositRefund { get; set; }
    [BsonIgnoreIfNull] public PosCancellation? PosCancellation { get; set; }
    public decimal? RentalTotal { get; set; }
    public decimal? DepositAmount { get; set; }
    [BsonIgnoreIfNull] public DateTime? DepositDeadlineUtc { get; set; }
    [BsonIgnoreIfDefault] public bool DemoDepositCheckout { get; set; }
    [BsonElement("coach_id"), BsonIgnoreIfNull] public string? CoachId { get; set; }
    [BsonIgnoreIfNull] public string? CoachName { get; set; }
    public bool CoachConfirmed { get; set; }
    public bool CancellationRequested { get; set; }
    [BsonIgnoreIfNull] public ScheduleChangeRecord? ScheduleChange { get; set; }

    [BsonId] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    // AccountId is the legacy BSON ownership scope; guest and staff prefixes are not customer login IDs.
    public string AccountId { get; set; } = "";
    [BsonIgnoreIfNull] public string? BookingSource { get; set; }
    public string Email { get; set; } = "";
    [BsonElement("reservation_id")] public string ReservationId { get; set; } = "";
    // Migration 021 requires the historical BSON field to mirror the public ID.
    public string Reference { get => ReservationId; set => ReservationId = value; }
    public string Service { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ReviewDeadlineUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? ReviewStartsUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime[]? ReviewAlertsUtc { get; set; }
    public string[] ResourceIds { get; set; } = [];
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Phone { get; set; } = "";
    public int Attendees { get; set; }
    [BsonIgnoreIfNull] public DateOnly? ContactBirthdate { get; set; }
    [BsonIgnoreIfNull] public int? ContactAge { get; set; }
    [BsonIgnoreIfNull] public string? ContactAddress { get; set; }
    [BsonIgnoreIfNull] public int? NonPlayerGuests { get; set; }
    public string Notes { get; set; } = "";
    public bool PrivacyAccepted { get; set; }
    public string IdempotencyKey { get; set; } = "";
    [BsonElement("PayloadHash")] public string SubmissionHash { get; set; } = "";
    public List<HistoryRecord> History { get; set; } = [];
    public bool HasDemoDeposit() => PaymentStatus == "DepositReceived" && DepositAmount is > 0 && PosDeposit is null
        && History.Any(entry => entry.EventType == "DemoPaymentRecorded" && entry.Actor is "Local checkout" or "Demo POS");
    [BsonIgnoreIfNull] public int[]? CustomerReadHistory { get; set; }
    [BsonIgnoreIfNull] public int[]? CustomerDismissedHistory { get; set; }
}

public sealed class HistoryRecord
{
    [BsonIgnoreIfNull, BsonRepresentation(MongoDB.Bson.BsonType.Decimal128)] public decimal? AgreedVipPrice { get; set; }
    [BsonIgnoreIfNull] public ReservationAttendanceSnapshot? AttendanceBefore { get; set; }
    [BsonIgnoreIfNull] public ReservationAttendanceSnapshot? AttendanceAfter { get; set; }
    [BsonIgnoreIfNull] public ScheduleChangeRecord? ScheduleChange { get; set; }
    [BsonIgnoreIfNull] public string? CommandId { get; set; }
    [BsonIgnoreIfNull] public string? CommandHash { get; set; }
    [BsonIgnoreIfNull] public string? PreviousReservationStatus { get; set; }
    [BsonIgnoreIfNull] public string? EventType { get; set; }
    [BsonIgnoreIfNull] public string? ReservationStatus { get; set; }
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime AtUtc { get; set; }
    public string Actor { get; set; } = "";
}

public sealed class ReservationAttendanceSnapshot
{
    public string Status { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? CheckedInUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? CheckedOutUtc { get; set; }
    public static ReservationAttendanceSnapshot From(ReservationRecord record) => new()
    {
        Status = record.Status,
        StartUtc = record.StartUtc,
        EndUtc = record.EndUtc,
        CheckedInUtc = record.CheckedInUtc,
        CheckedOutUtc = record.CheckedOutUtc
    };
}

public sealed class ScheduleChangeRecord
{
    [BsonIgnoreIfNull] public ReservationChangeDetails? Details { get; set; }
    public string Id { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public long BaseRevision { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTime RequestedUtc { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime OriginalStartUtc { get; set; }
    public DateTime OriginalEndUtc { get; set; }
    public string[] OriginalResourceIds { get; set; } = [];
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string[] ResourceIds { get; set; } = [];
    public Dictionary<string, string> ResourceNames { get; set; } = [];
    public string Reason { get; set; } = "";
}

public sealed record ReservationChangeDetails(string Service, string? ServiceEntryId, string? ServiceTitle,
    long? ServiceRevision, string FirstName, string LastName, string Phone, string Email, DateOnly? ContactBirthdate,
    string? ContactAddress, int Attendees, int? NonPlayerGuests, string Notes, decimal? Total);

public sealed class ScheduleBlock
{
    [BsonIgnoreIfNull] public DateTime? ReleasedUtc { get; set; }
    [BsonIgnoreIfNull] public string? ReleasedBy { get; set; }
    [BsonIgnoreIfNull] public string? ReleaseReason { get; set; }
    [BsonIgnoreIfNull] public string? Reason { get; set; }
    [BsonIgnoreIfNull] public string? CreatedBy { get; set; }
    [BsonIgnoreIfNull] public DateTime? CreatedUtc { get; set; }
    [BsonIgnoreIfNull] public string? SubmissionHash { get; set; }
    [BsonId] public string Id { get; set; } = "";
    [BsonElement("block_id")] public string BlockId => BusinessIdentifier.Format("BLK", Id);
    public string[] ResourceIds { get; set; } = [];
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
}

public sealed class OutboxRecord
{
    [BsonId] public string Id { get; set; } = "";
    [BsonElement("outbox_id")] public string OutboxId => BusinessIdentifier.Format("OUT", Id);
    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string? ReservationId { get; set; }
    public string? RequiredStatus { get; set; }
    public DateTime DueUtc { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public string? LeaseToken { get; set; }
    public DateTime? SentUtc { get; set; }
    public int Attempts { get; set; }
    public bool Failed { get; set; }
    [BsonIgnoreIfNull] public string? ProgramLessonId { get; set; }
    [BsonIgnoreIfNull] public DateTime? ReminderStartUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? ExpiresUtc { get; set; }
    [BsonIgnoreIfNull] public string? VerificationId { get; set; }
    [BsonIgnoreIfNull] public DateTime? VerificationIssuedUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? SuppressedUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? LastAttemptUtc { get; set; }
    [BsonIgnoreIfNull] public DateTime? FailedUtc { get; set; }
    [BsonIgnoreIfNull] public string? FailureType { get; set; }
    [BsonIgnoreIfNull] public Dictionary<string, DateTime>? ReadThroughByAdmin { get; set; }
    [BsonIgnoreIfNull] public Dictionary<string, DateTime>? ArchivedThroughByAdmin { get; set; }
}

public sealed class ParticipantRecord
{
    public string ResourceId { get; set; } = "";
    public int Players { get; set; }
    public int NonPlayers { get; set; }
}
public sealed class GuestVerificationRecord
{
    [BsonElement("ProtectedDraft")] public string? ProtectedContext { get; set; }
    [BsonIgnoreIfNull] public string? Purpose { get; set; }
    [BsonId] public string Id { get; set; } = "";
    public string Email { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public DateTime SentUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime? VerifiedUtc { get; set; }
    [BsonElement("ConsumedKey")] public string? ConsumedBySubmissionKey { get; set; }
}

public sealed record EmailDeliveryQuota(string Id, int Limit, TimeSpan Window, TimeSpan Cooldown);
public sealed class RecoveryDeliveryRecord
{
    [BsonId] public string Id { get; set; } = "";
    public long Version { get; set; }
    public List<DateTime> IssuedUtc { get; set; } = [];
    public DateTime ExpiresUtc { get; set; }
}
