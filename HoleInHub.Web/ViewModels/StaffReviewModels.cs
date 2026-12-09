using HoleInHub.Business.Reservations;

namespace HoleInHubReservationManagementSubsystem.ViewModels;

public sealed record StaffReviewQueue(IReadOnlyList<ReservationDto> Items, string Filter, string? Day, string Sort, DateTime Now)
{
    public int Page { get; init; }
    public bool HasMore { get; init; }
    public const string DefaultSection = "pending";
    public static IReadOnlyList<(string Key, string Label, string Title)> Sections { get; } =
    [
        ("pending", "Pending", "Pending reviews"),
        ("overdue", "Overdue", "Overdue requests"),
        ("changes", "Schedule changes", "Schedule changes"),
        ("cancellation-requests", "Cancellation requests", "Cancellation requests"),
        ("cancellations", "Cancellations", "Cancelled reservations"),
        ("all-cancellations", "All cancellations", "All cancellations"),
        ("deposit", "Deposits", "Deposits"),
        ("settlement", "Awaiting settlement", "Awaiting settlement"),
        ("expired", "Expired requests", "Expired requests")
    ];

    public static bool IsCancellationSection(string? section) =>
        section is "all-cancellations" or "cancellations" or "cancellation-requests";

    public static string? CancellationReason(ReservationDto booking)
    {
        if (booking.Status != "Cancelled" && !booking.CancellationRequested) { return null; }
        var history = booking.History.Reverse().OrderByDescending(entry => entry.AtUtc);
        if (booking.Status == "Cancelled")
        {
            var cancellation = history.SkipWhile(entry => entry.Status != "Cancelled").ToArray();
            if (cancellation.FirstOrDefault()?.Reason is { } reason && !string.IsNullOrWhiteSpace(reason)) { return reason; }
            return cancellation.Skip(1).TakeWhile(entry => entry.Status is not ("Cancellation declined" or "Cancelled"))
                .FirstOrDefault(entry => entry.Status == "Cancellation requested")?.Reason;
        }
        return history.FirstOrDefault(entry => entry.Status == "Cancellation requested")?.Reason;
    }

    public static string? CancellationView(string? section) => section switch
    {
        "all-cancellations" => "all",
        "cancellation-requests" => "requests",
        _ => null
    };

    public static string SectionKey(string? key) => key == "closed" ? "expired"
        : Sections.Any(section => section.Key == key) ? key! : DefaultSection;

    public IEnumerable<ReservationDto> Visible
    {
        get
        {
            if (Page > 0) { return Items; }
            var matches = Items.Where(x => (Day is null || Local(x.StartUtc).ToString("yyyy-MM-dd") == Day) && Matches(x));
            return Sort == "session"
                ? matches.OrderBy(x => !Overdue(x)).ThenBy(x => x.StartUtc)
                : Filter == "expired"
                    ? matches.OrderByDescending(x => x.ReviewDeadlineUtc).ThenBy(x => x.StartUtc)
                    : matches.OrderBy(x => Deadline(x) ?? DateTime.MaxValue).ThenBy(x => x.StartUtc);
        }
    }

    private bool Matches(ReservationDto booking) => Filter switch
    {
        "expired" => booking.Status == "Expired",
        "cancellations" => booking.Status == "Cancelled",
        "cancellation-requests" => booking.CancellationRequested,
        "all-cancellations" => booking.Status == "Cancelled" || booking.CancellationRequested,
        "overdue" => ReservationService.IsReviewOverdue(booking, Now),
        _ => Type(booking) == Filter && !(Filter == "pending" && ReservationService.IsReviewOverdue(booking, Now))
    };
    public bool Overdue(ReservationDto booking) => Deadline(booking) is { } deadline && deadline <= Now;
    public static string Type(ReservationDto x) => x.CancellationRequested ? "cancellations"
        : x.ScheduleChange?.Status == "Pending" ? "changes" : IsDepositReview(x) ? "deposit" : "pending";
    public static bool IsDepositReview(ReservationDto x) => x.Service == "WholeShop" || x.PaymentStatus == "LatePayment"
        || x.DepositDeadlineUtc.HasValue && (x.Status == "Pending" && x.PaymentStatus == "AwaitingDeposit"
            || x.PaymentStatus == "DepositReceived" && x.Status is "Expired" or "Cancelled" or "Rejected");
    public static string Label(ReservationDto x, DateTime now) => Type(x) switch
    {
        "cancellations" => "Cancellation request",
        "changes" => "Schedule change",
        "deposit" => x.PaymentStatus is "LatePayment" or "Failed" or "CheckoutCancelled" or "DepositReceived" ? "Deposit issue" : "Awaiting deposit",
        _ => ReservationService.IsReviewOverdue(x, now) ? "Pending · Overdue" : "Pending review"
    };
    public static DateTime? Deadline(ReservationDto x) => x.Status == "Pending"
        ? x.PaymentStatus == "AwaitingDeposit" ? x.DepositDeadlineUtc ?? x.ReviewDeadlineUtc : x.ReviewDeadlineUtc : null;
    public static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, ReservationRules.Manila);
    public static string Bays(ReservationDto x) => x.Service == "WholeShop" ? "All bays"
        : string.Join(", ", x.ResourceIds.Select(id => x.ResourceNames.GetValueOrDefault(id, id)));
}

public sealed record StaffSettlementQueue(IReadOnlyList<SettlementQueueRow> Rows, IReadOnlyList<ReservationDto> CheckedIn,
    string? Reference, int Page, bool HasMore, DateTime Now);

public sealed record StaffReviewDetail(StaffReviewContext Context, StaffReviewQueue Queue, IReadOnlyList<StaffScheduleBay> Bays,
    bool FromQueue, string? ScheduleDate, string? Previous, string? Next, StaffAttendanceForm? AttendanceForm = null)
{
    public int PreviousPage { get; init; }
    public int NextPage { get; init; }
}

public sealed record StaffDeadline(DateTime Due, DateTime Now, bool Deposit)
{
    public string Urgency => Due <= Now ? "overdue" : Due <= Now.AddMinutes(5) ? "critical" : Due <= Now.AddMinutes(15) ? "soon" : "normal";
    public string Countdown
    {
        get
        {
            var minutes = (int)Math.Ceiling((Due - Now).TotalMinutes);
            return minutes <= 0 ? "Overdue" : minutes < 60 ? $"{minutes}m left" : $"{minutes / 60}h {minutes % 60}m left";
        }
    }
}
