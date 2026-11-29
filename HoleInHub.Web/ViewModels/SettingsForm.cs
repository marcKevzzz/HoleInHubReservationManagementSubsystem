using System.ComponentModel.DataAnnotations;
using HoleInHub.Business.Settings;
namespace HoleInHubReservationManagementSubsystem.ViewModels;

public sealed class SettingsForm : IValidatableObject
{
    internal const string DefaultBookingPolicy = """
        These terms govern your use of the Hole In Hub Golf & Lounge website and reservation system. By submitting a booking request or creating an account, you agree to them.

        Services

        We offer regular simulator bays (Bay 1 to Bay 5), VIP bays (VIP 1 and VIP 2), golf coaching, and whole-shop rentals. Coaching uses regular bays, and a whole-shop rental reserves every active bay exclusively. You may browse services and availability without signing in. Availability reflects recorded reservations and configured schedules, and does not detect physical occupancy.

        Reservations
        • Sessions last at least 30 minutes, in 30-minute increments, and must fit within operating hours.
        • Whole-shop rentals are available as a half day (3:00 PM to 9:00 PM) or from opening to midnight.
        • Online bookings require at least 30 minutes' notice for regular bays and 60 minutes for other services. There is no limit on how far ahead you may book.
        • A multi-bay booking is a single reservation. All requested bays are allocated together, or the request is declined.

        Booking Process

        To book online, verify your email with a one-time code, or sign in with a verified account. You will receive a receipt showing your request as Pending. When an ordinary online request is submitted, the requested bays are held for you immediately. Browsing alone, or an unverified draft, holds nothing.

        Our staff review requests during staffed operating hours. The review window is 30 minutes for regular bays and 60 minutes for VIP and coaching, and it pauses when we are closed. A booking is confirmed only when staff approve it and you receive a confirmation email. Coaching also requires confirmation from the coach.

        If a decision is not made in time, the bay hold is released and your request remains Pending, marked overdue. Staff may still confirm it before the session if the bays remain available, decline it, or send you a link to rebook. Requests that are never decided expire at the session start time.

        Cancellations and Changes

        You may cancel a Pending or Confirmed booking online up to one hour before the session begins.

        Confirmed regular and VIP customers may request a new schedule or duration at least one hour before the current start. One request may be open at a time, and the service, number of bays, and number of guests must stay the same. Staff approve a change only if the new slot is available, and your original booking remains in place until approval.

        Whole-Shop Rentals and Deposits

        Whole-shop rentals require a 50% deposit, due within 60 minutes of your request. When live payment integration is available, payment is processed through our point-of-sale system. A missing or failed payment response does not count as a verified deposit.

        Review the deposit amount and deadline at checkout. Your rental is confirmed after the deposit is verified.

        Arrival and No-Shows

        Confirmed bookings are held for one hour after the start time, or until the scheduled end if sooner. Staff may contact you during this time and decide whether to mark a no-show and release the bay. Late arrival does not extend your end time. Extensions require availability and staff approval.

        Accounts and Status Links

        Public sign-up creates customer accounts only. Verification codes expire after 10 minutes, allow five attempts, and may be resent after one minute. Your booking status link is private, so please do not share it. You are responsible for the accuracy of your email address and the security of your account.

        Communications

        We send confirmation emails after approval and a reminder approximately 15 minutes before your session. Delivery depends on a valid email address and our email provider. Our chatbot gives predefined answers to basic questions. It cannot approve bookings, and only staff confirmation is binding.

        Contact

        For questions about these terms or a specific reservation, contact holeinhub@gmail.com.
        """;

    internal const string DefaultPrivacyPolicy = """
        Information We Collect

        When you create an account or submit a reservation request, we collect:
        • your name, email address, and contact number
        • the services you select, your preferred date and time, and your attendance count
        • booking details, such as who is making the reservation and any notes you provide
        • account and verification information, including one-time email codes and your sign-in method
        • payment references and deposit status associated with a point-of-sale transaction when that integration is used. The current demonstration payment flow does not collect real money. We do not store card numbers.

        When staff create a booking on your behalf by phone, in person, or through messaging, they enter the details you provide. Conversations on Viber, SMS, Instagram, and Facebook remain on those platforms under their own policies.

        How We Use Your Information

        We use your information to:
        • process, confirm, change, and cancel reservations, and prevent double bookings
        • verify your email address and protect your account
        • send reservation confirmations, reminders, and account messages such as password recovery
        • coordinate payments and deposits with our point-of-sale system
        • maintain your reservation history and prepare internal reports on bookings, service use, and peak periods

        Availability and required-field checks may be automated. Ordinary reservation requests are reviewed by staff; coaching also needs coach confirmation. We use personal information as needed to provide or prepare the service you request, meet legal obligations, protect the service, or act on your consent where consent is required.

        How We Share Your Information

        Authorized Hole In Hub staff may access reservation and account details to manage bookings and provide service. We use service providers for application hosting, data storage, security, and transactional email. Payment references and deposit status may be shared with or received from the point-of-sale system. We may also disclose information when required by law or needed to establish, exercise, or defend legal claims.

        Retention and Security

        We retain personal information only for as long as needed for the purposes described here, legitimate business operations, applicable legal obligations, or legal claims. Verification challenges expire under their configured time limits. Retention periods differ by record type; there is not yet a single approved deletion period for reservation and account records.

        We use administrative, technical, and physical safeguards intended to protect personal information. Please keep your account credentials and private booking links secure. No online service can guarantee absolute security.

        Your Privacy Rights

        Subject to applicable law, you may ask to be informed about, access, correct, or object to the processing of your personal information, or request its blocking, erasure, or portability. You may withdraw consent for optional cookies using Customize. To make a privacy request, contact holeinhub@gmail.com. You may also raise a complaint with the National Privacy Commission of the Philippines.

        Changes to This Policy

        We may update this Privacy Policy when our practices or legal requirements change. The current version will be posted on this page.
        """;

    internal const string DefaultVenueRules = """
        Opening hours

        The venue is open Monday from 11:00 AM to midnight and Tuesday through Sunday from 10:00 AM to midnight. All times are Asia/Manila time. The available booking times shown on the website control on holidays, special events, and temporary closures.

        Bay and guest capacity

        Each bay accommodates up to six players. Total guest capacity is up to eight guests in a Regular bay and up to ten guests in a VIP bay. Your reservation confirmation and the limit shown for the selected service control. Coaching uses a Regular bay. A whole-shop rental reserves all active bays.

        Arrival and session time

        Please arrive ready to use the bay at your confirmed start time. A late arrival does not automatically extend the scheduled end time. Any extension requires staff approval and available capacity. Staff manage attendance and no-show decisions; a booking is not automatically marked as a no-show by the website.

        Equipment and conduct

        Use simulators and other venue equipment carefully and follow staff instructions. Keep the bay safe for your group and other guests, and tell staff promptly if equipment is damaged or not working. Staff may pause use of equipment when needed for safety, maintenance, or proper operation.

        Changes and cancellations

        Online cancellation and change rules are described in the Terms and Conditions and in your booking status. Whole-shop rental changes or cancellations must be reviewed by venue staff because they involve the full venue allocation and a separate deposit process.

        For questions about these rules, contact holeinhub@gmail.com.
        """;

    public long Revision { get; set; } = -1;
    [Required] public string CommandId { get; set; } = Guid.NewGuid().ToString("N");
    public bool OnlineEnabled { get; set; }
    public bool DurationsApproved { get; set; }
    [Range(0, 1439)] public int ReviewStartMinutes { get; set; }
    [Range(1, 1440)] public int ReviewEndMinutes { get; set; }
    public int[] ReviewDays { get; set; } = [];
    [StringLength(6000)] public string? StaffEmails { get; set; }
    [Required, StringLength(120)] public string VenueName { get; set; } = "Hole In Hub Golf & Lounge";
    [EmailAddress, StringLength(254)] public string? ContactEmail { get; set; }
    [StringLength(16), RegularExpression(HoleInHub.Business.Accounts.ContactRules.PhonePattern, ErrorMessage = HoleInHub.Business.Accounts.ContactRules.PhoneError)] public string? ContactPhone { get; set; }
    [StringLength(12000)] public string? BookingPolicy { get; set; }
    [StringLength(12000)] public string? PrivacyPolicy { get; set; }
    [StringLength(12000)] public string? VenueRules { get; set; }
    [Required, StringLength(300)] public string CompanyAddress { get; set; } = SettingsEdit.DefaultCompanyAddress;
    [Required, StringLength(80)] public string MondayHours { get; set; } = SettingsEdit.DefaultMondayHours;
    [Required, StringLength(80)] public string OtherDaysHours { get; set; } = SettingsEdit.DefaultOtherDaysHours;
    [Required, StringLength(512)] public string FacebookUrl { get; set; } = SettingsEdit.DefaultFacebookUrl;
    [Required, StringLength(512)] public string InstagramUrl { get; set; } = SettingsEdit.DefaultInstagramUrl;
    [Required, StringLength(512)] public string TikTokUrl { get; set; } = SettingsEdit.DefaultTikTokUrl;
    [Required, StringLength(512)] public string GrabUrl { get; set; } = SettingsEdit.DefaultGrabUrl;
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public IReadOnlyDictionary<string, PublishedPolicy> Publications { get; set; } = new Dictionary<string, PublishedPolicy>();
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public DateTime? UpdatedUtc { get; set; }
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var (field, value, domain) in new[] {
            (nameof(FacebookUrl), FacebookUrl, "facebook.com"),
            (nameof(InstagramUrl), InstagramUrl, "instagram.com"),
            (nameof(TikTokUrl), TikTokUrl, "tiktok.com"),
            (nameof(GrabUrl), GrabUrl, "grab.com") })
        {
            if (!OperationalSettings.ValidProfile(value, domain))
            { yield return new($"Enter an HTTPS profile URL on {domain}.", [field]); }
        }
        var recipients = Command().StaffEmails;
        if (recipients.Length > 20 || recipients.Any(email => email.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email))
        { yield return new("Enter up to 20 valid alert email addresses.", [nameof(StaffEmails)]); }
        if (OnlineEnabled && !DurationsApproved)
        { yield return new("Approve session durations to accept online requests.", [nameof(DurationsApproved)]); }
        if (OnlineEnabled && ReviewDays.Length > 0 && ReviewEndMinutes > ReviewStartMinutes &&
            !ReviewDays.Any(day => ReviewEndMinutes > 60 * HoleInHub.Business.Reservations.ReservationRules.OpeningHour((DayOfWeek)day)))
        { yield return new("Choose an end time during venue hours on a staffed day.", [nameof(ReviewEndMinutes)]); }
        if (ReviewEndMinutes <= ReviewStartMinutes)
        { yield return new("Choose an end time after the start time.", [nameof(ReviewEndMinutes)]); }
        if (OnlineEnabled && ReviewDays.Length == 0)
        { yield return new("Select at least one staffed day for online requests.", [nameof(ReviewDays)]); }
        if (OnlineEnabled && string.IsNullOrWhiteSpace(StaffEmails))
        { yield return new("Add an alert recipient for online requests.", [nameof(StaffEmails)]); }
    }

    public SettingsEdit Command() => new()
    {
        Revision = Revision,
        CommandId = CommandId,
        OnlineEnabled = OnlineEnabled,
        DurationsApproved = DurationsApproved,
        ReviewStartMinutes = ReviewStartMinutes,
        ReviewEndMinutes = ReviewEndMinutes,
        ReviewDays = ReviewDays,
        StaffEmails = (StaffEmails ?? "").Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        CompanyAddress = CompanyAddress,
        MondayHours = MondayHours,
        OtherDaysHours = OtherDaysHours,
        FacebookUrl = FacebookUrl,
        InstagramUrl = InstagramUrl,
        TikTokUrl = TikTokUrl,
        GrabUrl = GrabUrl,
        VenueName = VenueName,
        ContactEmail = ContactEmail ?? "",
        ContactPhone = ContactPhone ?? "",
        BookingPolicy = BookingPolicy ?? "",
        PrivacyPolicy = PrivacyPolicy ?? "",
        VenueRules = VenueRules ?? "",

    };
    public static SettingsForm From(SettingsEdit edit) => new()
    {
        Revision = edit.Revision,
        OnlineEnabled = edit.OnlineEnabled,
        DurationsApproved = edit.DurationsApproved,
        ReviewStartMinutes = edit.ReviewStartMinutes,
        ReviewEndMinutes = edit.ReviewEndMinutes,
        ReviewDays = edit.ReviewDays,
        StaffEmails = string.Join("\n", edit.StaffEmails),
        CompanyAddress = edit.CompanyAddress,
        MondayHours = edit.MondayHours,
        OtherDaysHours = edit.OtherDaysHours,
        FacebookUrl = edit.FacebookUrl,
        InstagramUrl = edit.InstagramUrl,
        TikTokUrl = edit.TikTokUrl,
        GrabUrl = edit.GrabUrl,
        VenueName = edit.VenueName,
        ContactEmail = edit.ContactEmail,
        ContactPhone = edit.ContactPhone,
        BookingPolicy = string.IsNullOrWhiteSpace(edit.BookingPolicy) ? DefaultBookingPolicy : edit.BookingPolicy,
        PrivacyPolicy = string.IsNullOrWhiteSpace(edit.PrivacyPolicy) ? DefaultPrivacyPolicy : edit.PrivacyPolicy,
        VenueRules = string.IsNullOrWhiteSpace(edit.VenueRules) ? DefaultVenueRules : edit.VenueRules,

        Publications = edit.Publications,
        UpdatedUtc = edit.UpdatedUtc
    };
}
