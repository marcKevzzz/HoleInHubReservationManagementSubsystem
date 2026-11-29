using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using HoleInHub.Business.Reservations;
using HoleInHub.Data.Settings;
using Microsoft.Extensions.Options;
namespace HoleInHub.Business.Settings;

public sealed record PublishedPolicy(string Text, DateTime? PublishedUtc);
public sealed class SettingsEdit
{
    public long Revision { get; set; } = -1;
    public string CommandId { get; set; } = Guid.NewGuid().ToString("N");
    public bool OnlineEnabled { get; set; }
    public bool DurationsApproved { get; set; }
    public int ReviewStartMinutes { get; set; }
    public int ReviewEndMinutes { get; set; } = 1440;
    public int[] ReviewDays { get; set; } = [];
    public string[] StaffEmails { get; set; } = [];
    public string VenueName { get; set; } = "Hole In Hub Golf & Lounge";
    public string ContactEmail { get; set; } = "";
    public string ContactPhone { get; set; } = "";
    public string BookingPolicy { get; set; } = "";
    public string PrivacyPolicy { get; set; } = "";
    public string VenueRules { get; set; } = "";
    public const string DefaultCompanyAddress = "3rd Floor, EK Building, 50 Holy Spirit Drive, Quezon City, Metro Manila, Philippines";
    public string CompanyAddress { get; set; } = DefaultCompanyAddress;
    public const string DefaultMondayHours = "11 AM–midnight";
    public string MondayHours { get; set; } = DefaultMondayHours;
    public const string DefaultOtherDaysHours = "10 AM–midnight";
    public string OtherDaysHours { get; set; } = DefaultOtherDaysHours;
    public const string DefaultFacebookUrl = "https://www.facebook.com/profile.php?id=61589175118662";
    public string FacebookUrl { get; set; } = DefaultFacebookUrl;
    public const string DefaultInstagramUrl = "https://www.instagram.com/holeinhub_golf_lounge/";
    public string InstagramUrl { get; set; } = DefaultInstagramUrl;
    public const string DefaultTikTokUrl = "https://www.tiktok.com/@hole.in.hub.golf";
    public const string DefaultGrabUrl = "https://www.grab.com/ph/";
    public string TikTokUrl { get; set; } = DefaultTikTokUrl;
    public string GrabUrl { get; set; } = DefaultGrabUrl;
    public Dictionary<string, PublishedPolicy> Publications { get; set; } = [];
    public string UpdatedBy { get; set; } = "";
    public DateTime? UpdatedUtc { get; set; }
}
public sealed class OperationalSettings(SystemSettingsPersistence persistence, IOptions<ReservationPolicy> defaults, TimeProvider clock)
{
    private SettingsEdit? cached;
    public async Task<SettingsEdit> GetAsync(CancellationToken ct)
    {
        if (cached is not null) { return cached; }
        var row = await persistence.GetAsync(ct);
        cached = row is null ? new SettingsEdit
        {
            OnlineEnabled = defaults.Value.Approved,
            DurationsApproved = defaults.Value.DurationsApproved,
            ReviewStartMinutes = (int)defaults.Value.ReviewStart.TotalMinutes,
            ReviewEndMinutes = (int)defaults.Value.ReviewEnd.TotalMinutes,
            ReviewDays = defaults.Value.ReviewDays,
            StaffEmails = defaults.Value.StaffEmails
        }
            : new SettingsEdit
            {
                Revision = row.Revision,
                OnlineEnabled = row.OnlineEnabled,
                DurationsApproved = row.DurationsApproved,
                ReviewStartMinutes = row.ReviewStartMinutes,
                ReviewEndMinutes = row.ReviewEndMinutes,
                ReviewDays = row.ReviewDays,
                StaffEmails = row.StaffEmails,
                CompanyAddress = row.CompanyAddress ?? SettingsEdit.DefaultCompanyAddress,
                MondayHours = row.MondayHours ?? SettingsEdit.DefaultMondayHours,
                OtherDaysHours = row.OtherDaysHours ?? SettingsEdit.DefaultOtherDaysHours,
                FacebookUrl = row.FacebookUrl ?? SettingsEdit.DefaultFacebookUrl,
                InstagramUrl = row.InstagramUrl ?? SettingsEdit.DefaultInstagramUrl,
                TikTokUrl = row.TikTokUrl ?? SettingsEdit.DefaultTikTokUrl,
                GrabUrl = row.GrabUrl ?? SettingsEdit.DefaultGrabUrl,
                VenueName = row.VenueName,
                ContactEmail = row.ContactEmail,
                ContactPhone = row.ContactPhone,
                BookingPolicy = row.BookingPolicy,
                PrivacyPolicy = row.PrivacyPolicy,
                VenueRules = row.VenueRules,
                Publications = row.Publications?.ToDictionary(pair => pair.Key, pair => new PublishedPolicy(pair.Value.Text, pair.Value.PublishedUtc)) ?? (row.PoliciesPublished ? new()
                {
                    [nameof(SettingsEdit.PrivacyPolicy)] = new(row.PrivacyPolicy, null),
                    [nameof(SettingsEdit.BookingPolicy)] = new(row.BookingPolicy, null),
                    [nameof(SettingsEdit.VenueRules)] = new(row.VenueRules, null)
                } : []),
                UpdatedBy = row.UpdatedBy,
                UpdatedUtc = row.UpdatedUtc
            };
        return cached;
    }
    public static ReservationPolicy Apply(SettingsEdit edit, ReservationPolicy deployment) => new()
    {
        Approved = edit.OnlineEnabled,
        DurationsApproved = edit.DurationsApproved,
        ReviewStart = TimeSpan.FromMinutes(edit.ReviewStartMinutes),
        ReviewEnd = TimeSpan.FromMinutes(edit.ReviewEndMinutes),
        ReviewDays = edit.ReviewDays,
        StaffEmails = string.IsNullOrWhiteSpace(deployment.StaffEmailOverride) ? edit.StaffEmails : [deployment.StaffEmailOverride],
        DemoPaymentsEnabled = deployment.DemoPaymentsEnabled
    };
    public async Task<ReservationPolicy> PolicyAsync(CancellationToken ct) => Apply(await GetAsync(ct), defaults.Value);
    public static bool ValidProfile(string value, string domain) =>
            value.Length <= 512 && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort
            && (uri.Host == domain || uri.Host == "www." + domain) && uri.AbsolutePath.Length > 1;

    public static void Validate(SettingsEdit edit)
    {
        if (!ValidProfile(edit.FacebookUrl, "facebook.com") || !ValidProfile(edit.InstagramUrl, "instagram.com") || !ValidProfile(edit.TikTokUrl, "tiktok.com") || !ValidProfile(edit.GrabUrl, "grab.com"))
        { throw new ArgumentException("Enter an HTTPS profile URL for each listed social network."); }
        if (string.IsNullOrWhiteSpace(edit.CompanyAddress) || edit.CompanyAddress.Length > 300
            || string.IsNullOrWhiteSpace(edit.MondayHours) || edit.MondayHours.Length > 80
            || string.IsNullOrWhiteSpace(edit.OtherDaysHours) || edit.OtherDaysHours.Length > 80)
        { throw new ArgumentException("Enter the company address and both sets of public opening hours."); }
        if (edit.Revision < -1 || !Guid.TryParseExact(edit.CommandId, "N", out _) || string.IsNullOrWhiteSpace(edit.VenueName) || edit.VenueName.Length > 120
            || edit.ContactEmail.Length > 254 || edit.ContactPhone.Length > 40 || edit.ContactPhone.Length > 0 && !HoleInHub.Business.Accounts.ContactRules.IsPhone(edit.ContactPhone) || edit.ContactEmail.Length > 0 && !MailAddress.TryCreate(edit.ContactEmail, out _)
            || edit.BookingPolicy.Length > 12000 || edit.PrivacyPolicy.Length > 12000 || edit.VenueRules.Length > 12000)
        { throw new ArgumentException("Check the venue details and policy text limits."); }
        if (edit.ReviewStartMinutes is < 0 or >= 1440 || edit.ReviewEndMinutes is < 1 or > 1440 || edit.ReviewStartMinutes >= edit.ReviewEndMinutes
            || edit.ReviewDays.Length > 7 || edit.ReviewDays.Any(day => day is < 0 or > 6) || edit.ReviewDays.Distinct().Count() != edit.ReviewDays.Length
            || edit.StaffEmails.Length > 20 || edit.StaffEmails.Any(email => email.Length > 254 || !MailAddress.TryCreate(email, out var address) || address.Address != email))
        { throw new ArgumentException("Choose valid review hours, days, and up to 20 email recipients."); }
        if (edit.OnlineEnabled)
        {
            try { Apply(edit, new()).ValidateCoverage(DateTimeOffset.UtcNow); }
            catch (ReservationValidationException) { throw new ArgumentException("To open online requests, approve the duration policy and configure review days, staffed hours, and at least one alert recipient."); }
        }
    }
    public async Task SaveAsync(SettingsEdit edit, string actor, CancellationToken ct)
    {
        Validate(edit);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { edit, actor })));
        edit.Publications = (await GetAsync(ct)).Publications;
        await WriteAsync(edit, actor, hash, ct);
    }

    public async Task<DateTime> PublishAsync(string field, string text, long revision, string actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 12000)
        { throw new ArgumentException("Enter policy text of up to 12,000 characters."); }
        var edit = await GetAsync(ct);
        if (edit.Revision != revision) { throw new InvalidOperationException("Settings changed. Reload before publishing."); }
        text = text.Trim();
        switch (field)
        {
            case nameof(SettingsEdit.PrivacyPolicy): edit.PrivacyPolicy = text; break;
            case nameof(SettingsEdit.BookingPolicy): edit.BookingPolicy = text; break;
            case nameof(SettingsEdit.VenueRules): edit.VenueRules = text; break;
            default: throw new ArgumentException("Choose a valid policy.");
        }
        var published = clock.GetUtcNow().UtcDateTime;
        edit.Publications[field] = new(text, published);
        edit.CommandId = Guid.NewGuid().ToString("N");
        await WriteAsync(edit, actor, edit.CommandId, ct);
        return published;
    }

    private async Task WriteAsync(SettingsEdit edit, string actor, string hash, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actor)) { throw new ArgumentException("Sign in before saving settings."); }
        await persistence.SaveAsync(new SystemSettingsRecord
        {
            CommandId = edit.CommandId,
            CommandHash = hash,
            OnlineEnabled = edit.OnlineEnabled,
            DurationsApproved = edit.DurationsApproved,
            ReviewStartMinutes = edit.ReviewStartMinutes,
            ReviewEndMinutes = edit.ReviewEndMinutes,
            ReviewDays = edit.ReviewDays.Order().ToArray(),
            StaffEmails = edit.StaffEmails.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            CompanyAddress = edit.CompanyAddress.Trim(),
            MondayHours = edit.MondayHours.Trim(),
            OtherDaysHours = edit.OtherDaysHours.Trim(),
            FacebookUrl = edit.FacebookUrl.Trim(),
            InstagramUrl = edit.InstagramUrl.Trim(),
            TikTokUrl = edit.TikTokUrl.Trim(),
            GrabUrl = edit.GrabUrl.Trim(),
            VenueName = edit.VenueName.Trim(),
            ContactEmail = edit.ContactEmail.Trim(),
            ContactPhone = edit.ContactPhone.Trim(),
            BookingPolicy = edit.BookingPolicy.Trim(),
            PrivacyPolicy = edit.PrivacyPolicy.Trim(),
            VenueRules = edit.VenueRules.Trim(),
            Publications = edit.Publications.ToDictionary(pair => pair.Key, pair => new PolicyPublication(pair.Value.Text, pair.Value.PublishedUtc)),
            PoliciesPublished = edit.Publications.Count > 0,
            UpdatedBy = actor,
            UpdatedUtc = clock.GetUtcNow().UtcDateTime
        }, edit.Revision, ct);
        cached = null;
    }
}
