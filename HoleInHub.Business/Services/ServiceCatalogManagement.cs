using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using HoleInHub.Business.Reservations;
using HoleInHub.Data.Services;
namespace HoleInHub.Business.Services;

public sealed record ServiceMedia(byte[] Content, string ContentType);
public sealed class ServiceImpactException(string message, string acknowledgement) : Exception(message)
{
    public string Acknowledgement { get; } = acknowledgement;
}
public sealed record ServiceEdit(string Id, long Revision, string CommandId, bool Create, string Title, string Summary,
    string RateText, string Details, string BookingService, string Action, string ActionLabel, int Order, bool Active,
    string DepositType, decimal DepositValue, string[] Images)
{
    public int? DepositMinimumMinutes { get; init; }
    public int? DepositMinimumBays { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? BookingClips { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? BookingCoverClip { get; init; }
    public string[]? CoachIds { get; init; }
    public bool JuniorOnly { get; set; }
    public DateOnly? SeasonStart { get; set; }
    public DateOnly? SeasonEnd { get; set; }
    public int? MaxPax { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? CustomerSelectsBays { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AllowedBayIds { get; init; }
    public ServicePricing? Pricing { get; init; }
    public string BookingTypeName { get; init; } = "";
    public string[] ImageOrder { get; init; } = [];
    public ServiceAvailabilityRule[]? AvailabilityRules { get; init; }
    public string? ImpactAcknowledgement { get; init; }
}
public sealed partial class ServiceCatalog
{
    public static IReadOnlyList<string> BookingTypes { get; } = ["Regular", "VIP", "PhilippineCoach", "KpgaPro", "KpgaGroup", "WholeShop"];
    public static ServiceEdit WithBaseRate(ServiceEdit item, decimal amount)
    {
        var pricing = (item.Pricing ?? PricingRules.Default(item.BookingService)) with { BaseRate = amount };
        PricingRules.Validate(item.BookingService, pricing);
        var label = PricingRules.Summary(item.BookingService, pricing);
        if (SeasonalRental.IsPackage(item.Id))
        {
            var rates = pricing.RentalOverrides.Select(r => r.HalfDayRate).Append(amount);
            label = $"₱{rates.Min():#,##0.##}–₱{rates.Max():#,##0.##} / eight hours";
        }
        return item with { Pricing = pricing, RateText = label };
    }
    public static string[] ImagePaths(ServiceCatalogRecord record) =>
        (record.Images.Length > 0 ? record.Images : [record.ImagePath]).Where(ValidImagePath).Distinct().ToArray();
    private static bool ValidImagePath(string path) => path.StartsWith("/media/", StringComparison.Ordinal)
        && !path.Contains("..") && !path.Contains('\\') && !path.Contains('?') && !path.Contains('#') && !path.Any(char.IsControl);
    public static string FormatDeposit(string type, decimal value) => type switch
    {
        "Peso" => value.ToString("C", CultureInfo.GetCultureInfo("en-PH")) + " deposit",
        "Percentage" => value.ToString("0.##", CultureInfo.InvariantCulture) + "% deposit",
        _ => ""
    };
    private static ServiceEdit Edit(ServiceCatalogRecord record) => new(record.Id, record.Revision,
        Guid.NewGuid().ToString("N"), false, record.Title, record.Summary, record.RateText, record.Details,
        record.BookingService, record.Action, record.ActionLabel, record.Order, record.Active,
        record.DepositType, record.DepositValue, ImagePaths(record))
    { DepositMinimumMinutes = record.DepositMinimumMinutes, DepositMinimumBays = record.DepositMinimumBays, CoachIds = record.CoachIds, JuniorOnly = record.JuniorOnly, SeasonStart = record.SeasonStart, SeasonEnd = record.SeasonEnd, MaxPax = record.MaxPax, CustomerSelectsBays = record.CustomerSelectsBays, AllowedBayIds = record.AllowedBayIds, Pricing = record.Pricing, BookingTypeName = record.BookingTypeName, AvailabilityRules = record.AvailabilityRules, BookingClips = record.BookingClips, BookingCoverClip = record.BookingCoverClip };
    public async Task<IReadOnlyList<ServiceEdit>> GetAllAsync(CancellationToken ct) =>
        (await persistence.GetAllAsync(ct)).Select(Edit).ToArray();
    public async Task<ServiceEdit?> GetAsync(string id, CancellationToken ct) =>
        await persistence.GetAsync(id, ct) is { } record ? Edit(record) : null;

    public Task<string[]> GetTypeNamesAsync(CancellationToken ct) => persistence.GetTypeNamesAsync(ct);

    public Task RemoveTypeAsync(string? name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
        { throw new ArgumentException("Choose a saved service type."); }
        return persistence.RemoveTypeAsync(name, ct);
    }

    public Task SaveTypeAsync(string? currentName, string? name, string actor, CancellationToken ct)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 80 || trimmed.Any(char.IsControl))
        { throw new ArgumentException("Enter a service type name of up to 80 characters."); }
        if (string.IsNullOrWhiteSpace(actor))
        { throw new ArgumentException("Sign in again before saving."); }
        return persistence.SaveTypeAsync(string.IsNullOrEmpty(currentName) ? null : currentName, trimmed, actor, ct);
    }
    public async Task<ServiceMedia?> ImageAsync(string id, CancellationToken ct)
    {
        if (!Guid.TryParseExact(id, "N", out _))
        {
            return null;
        }

        var image = await persistence.ImageAsync(id, ct);
        return image is null ? null : new(image.Content, image.ContentType);
    }

    public async Task<IReadOnlyDictionary<string, string?>> MediaNamesAsync(string[] paths, CancellationToken ct)
    {
        const string prefix = "/media/services/";
        var ids = paths.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).Distinct()
            .Select(path => (Path: path, Id: System.IO.Path.GetFileNameWithoutExtension(path)))
            .Where(item => Guid.TryParseExact(item.Id, "N", out _)).ToDictionary(item => item.Path, item => item.Id);
        if (ids.Count == 0) { return new Dictionary<string, string?>(); }
        var names = await persistence.MediaNamesAsync(ids.Values.Distinct().ToArray(), ct);
        return ids.ToDictionary(pair => pair.Key, pair => names.GetValueOrDefault(pair.Value));
    }
    public static void Validate(ServiceEdit edit)
    {
        if (edit.AllowedBayIds is { } bays && (edit.BookingService == "WholeShop" || bays.Length is < 1 or > 100
            || bays.Any(string.IsNullOrWhiteSpace) || bays.Distinct(StringComparer.Ordinal).Count() != bays.Length))
        { throw new ArgumentException("Choose distinct bays for this service type."); }

        if (edit.CoachIds is { } coaches && (coaches.Length > 100 || coaches.Any(string.IsNullOrWhiteSpace)
            || coaches.Distinct(StringComparer.Ordinal).Count() != coaches.Length
            || coaches.Length > 0 && edit.BookingService is not ("PhilippineCoach" or "KpgaPro" or "KpgaGroup")))
        { throw new ArgumentException("Choose distinct coaches for a coaching service."); }
        if (edit.AvailabilityRules is { } availability) { Reservations.ServiceAvailabilityRules.Validate(availability); }
        if (edit.BookingTypeName.Length > 80 || edit.BookingTypeName.Any(char.IsControl))
        {
            throw new ArgumentException("Use up to 80 characters for the booking type name.");
        }
        if (edit.Id.Length is < 1 or > 80 || edit.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')
            || edit.Revision < 0 || !Guid.TryParseExact(edit.CommandId, "N", out _))
        {
            throw new ArgumentException("Reload the service and try again.");
        }

        if (string.IsNullOrWhiteSpace(edit.Title) || edit.Title.Length > 120 || string.IsNullOrWhiteSpace(edit.Summary) || edit.Summary.Length > 500
            || string.IsNullOrWhiteSpace(edit.RateText) || edit.RateText.Length > 160 || string.IsNullOrWhiteSpace(edit.Details) || edit.Details.Length > 12000
            || string.IsNullOrWhiteSpace(edit.ActionLabel) || edit.ActionLabel.Length > 60 || edit.Order is < 0 or > 9999)
        {
            throw new ArgumentException("Complete the service title, summary, rate, description and button label within their limits.");
        }

        if (SeasonalRental.IsPackage(edit.Id) && (edit.BookingService != "WholeShop" ||
            edit.Active && (edit.SeasonStart is null || edit.SeasonEnd is null || edit.SeasonEnd < edit.SeasonStart)))
        { throw new ArgumentException("Seasonal rentals require the rental service type and valid season dates before activation."); }
        if (!BookingTypes.Contains(edit.BookingService) || edit.Action is not ("Book" or "Contact"))
        {
            throw new ArgumentException("Choose a supported booking type and customer action.");
        }

        if (edit.Pricing is not null)
        {
            PricingRules.Validate(edit.BookingService, edit.Pricing);
            if (edit.Pricing.VipBayRate.HasValue && (edit.AllowedBayIds is null || edit.CustomerSelectsBays == false))
            { throw new PricingValidationException("VipBayRate", "Select Regular and VIP bays and allow customers to choose their bays."); }
        }

        if (edit.DepositType is not ("None" or "Peso" or "Percentage") || edit.DepositType != "None"
            && (edit.DepositValue <= 0 || edit.DepositValue > (edit.DepositType == "Percentage" ? 100 : 1000000)
                || decimal.Round(edit.DepositValue, 2) != edit.DepositValue))
        {
            throw new ArgumentException("Enter a deposit above zero, up to 100% or ₱1,000,000, with at most two decimal places.");
        }

        if (edit.DepositType != "None" && (edit.DepositMinimumMinutes is int minutes
            && (minutes is < 30 or > 840 || minutes % 30 != 0) || edit.DepositMinimumBays is < 1 or > 8))
        { throw new ArgumentException("Use a deposit duration from 30 to 840 minutes in 30-minute increments and a bay threshold from 1 to 8."); }

        if (edit.MaxPax is < 1 or > 80)
        {
            throw new ArgumentException("Max pax must be between 1 and 80.");
        }
        if (edit.Images.Length > 8 || edit.Images.Any(path => !ValidImagePath(path)))
        {
            throw new ArgumentException("Choose up to eight valid service images.");
        }
    }
    public static string ImageType(byte[] bytes)
    {
        if (bytes.Length is < 12 or > 4194304)
        {
            throw new ArgumentException("Each image must be a JPEG, PNG or WebP up to 4 MB.");
        }

        if (bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff)
        {
            return "image/jpeg";
        }

        if (bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            return "image/png";
        }

        if (System.Text.Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && System.Text.Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP")
        {
            return "image/webp";
        }

        throw new ArgumentException("Choose JPEG, PNG or WebP images.");
    }
    internal static (ServiceImageRecord[] Images, string[] Paths) PrepareGallery(string ownerId, string[] retained, string[] order, IReadOnlyList<byte[]> uploads, bool allowVideo = false, IReadOnlyList<string>? fileNames = null)
    {
        var images = uploads.Select((bytes, index) =>
        {
            var contentType = allowVideo && bytes.Length >= 16 && bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8)
                ? Mp4Type(bytes) : ImageType(bytes);
            var fileName = fileNames?.ElementAtOrDefault(index);
            var key = string.IsNullOrEmpty(fileName) ? ownerId : ownerId + "\0" + fileName + "\0";
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key).Concat(bytes).ToArray());
            return new ServiceImageRecord
            {
                Id = Convert.ToHexString(hash)[..32].ToLowerInvariant(),
                ContentType = contentType,
                FileName = fileName,
                Content = bytes
            };
        }).ToArray();
        var uploadPaths = images.Select(image => "/media/services/" + image.Id + (image.ContentType == "video/mp4" ? ".mp4" : "")).ToArray();
        var paths = retained.Concat(uploadPaths).Distinct().ToArray();
        if (order.Length > 0)
        {
            var ordered = order.Select(key => key.StartsWith("upload:", StringComparison.Ordinal)
                && int.TryParse(key[7..], out var index) && index >= 0 && index < images.Length
                    ? uploadPaths[index] : key).ToArray();
            if (ordered.Length != paths.Length || ordered.Distinct().Count() != paths.Length || ordered.Any(path => !paths.Contains(path)))
            {
                throw new ArgumentException("Reload the image order and try again.");
            }
            paths = ordered;
        }
        return (images, paths);
    }

    private static string Mp4Type(byte[] bytes)
    {
        var headerSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (bytes.Length > 12 * 1024 * 1024 || headerSize < 16 || headerSize > bytes.Length)
        { throw new ArgumentException("Use an MP4 video up to 12 MB."); }
        return "video/mp4";
    }

    public async Task SaveAsync(ServiceEdit edit, IReadOnlyList<byte[]> uploads, string actor, CancellationToken ct, IReadOnlyList<string>? fileNames = null)
    {
        Validate(edit);
        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new ArgumentException("Sign in again before saving.");
        }

        var prior = edit.Create ? null : await persistence.GetAsync(edit.Id, ct) ?? throw new ArgumentException("This service is no longer available.");
        var existing = prior is null ? [] : ImagePaths(prior);
        if (edit.Images.Any(path => !existing.Contains(path)))
        {
            throw new ArgumentException("Reload the existing service media.");
        }

        if (edit.Images.Length + uploads.Count is < 1 or > 8 || uploads.Sum(bytes => (long)bytes.Length) > 20 * 1024 * 1024)
        {
            throw new ArgumentException("Keep at least one photo and up to eight media files. Upload up to 20 MB per save.");
        }

        var (images, paths) = PrepareGallery(edit.Id, edit.Images, edit.ImageOrder, uploads, allowVideo: true, fileNames: fileNames);
        var cover = paths.FirstOrDefault(path => !BookingGallery.IsVideo(path))
            ?? throw new ArgumentException("Keep at least one photo for the service cover.");
        if (edit.BookingClips is { } clips) { BookingGallery.Validate(clips, edit.BookingCoverClip); }
        var commandHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { edit = edit with { ImpactAcknowledgement = null }, paths, actor })));
        var record = new ServiceCatalogRecord
        {
            MaxPax = edit.MaxPax,
            Id = edit.Id,
            Title = edit.Title.Trim(),
            Summary = edit.Summary.Trim(),
            Details = edit.Details.Trim(),
            RateText = edit.RateText.Trim(),
            Pricing = edit.Pricing,
            BookingService = edit.BookingService,
            CoachIds = edit.CoachIds,
            CustomerSelectsBays = edit.BookingService == "WholeShop" ? null : edit.CustomerSelectsBays,
            AllowedBayIds = edit.AllowedBayIds,
            JuniorOnly = edit.BookingService == "KpgaGroup" && edit.JuniorOnly,
            SeasonStart = edit.SeasonStart,
            SeasonEnd = edit.SeasonEnd,
            AvailabilityRules = edit.AvailabilityRules,
            BookingTypeName = edit.BookingTypeName.Trim(),
            Action = edit.Action,
            ActionLabel = edit.ActionLabel.Trim(),
            Order = edit.Order,
            Active = edit.Active,
            Images = paths,
            ImagePath = cover,
            BookingClips = edit.BookingClips ?? prior?.BookingClips,
            BookingCoverClip = edit.BookingClips is null ? prior?.BookingCoverClip
                : string.IsNullOrEmpty(edit.BookingCoverClip) ? null : edit.BookingCoverClip,
            DepositType = edit.DepositType,
            DepositValue = edit.DepositType == "None" ? 0 : edit.DepositValue,
            DepositMinimumMinutes = edit.DepositType == "None" ? null : edit.DepositMinimumMinutes,
            DepositMinimumBays = edit.DepositType == "None" ? null : edit.DepositMinimumBays,
            CommandId = edit.CommandId,
            CommandHash = commandHash,
            UpdatedBy = actor,
            UpdatedUtc = DateTime.UtcNow
        };
        await persistence.SaveAsync(record, edit.Revision, edit.Create, images, ct, bookings =>
        {
            var affected = new List<string>();
            foreach (var booking in bookings)
            {
                var local = TimeZoneInfo.ConvertTimeFromUtc(booking.StartUtc, Reservations.ReservationRules.Manila);
                var duration = (int)(booking.EndUtc - booking.StartUtc).TotalMinutes;
                try
                {
                    if (record.BookingService != booking.Service || record.MaxPax is int max && booking.Attendees > max
                        || record.AllowedBayIds is { } allowed && booking.ResourceIds.Any(id => !allowed.Contains(id)))
                    { affected.Add(booking.Reference); continue; }
                    if (booking.ClassSessionId is not null || booking.PackageId is not null) { continue; }
                    Reservations.ReservationService.PreviewServiceInterval(record, DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), duration, booking.Service);
                }
                catch (Reservations.ReservationValidationException) { affected.Add(booking.Reference); }
            }
            if (affected.Count == 0) { return; }
            affected.Sort(StringComparer.Ordinal);
            var acknowledgement = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { commandHash, affected })));
            if (edit.ImpactAcknowledgement != acknowledgement)
            { throw new ServiceImpactException($"{affected.Count} upcoming booking(s) fall outside the new rules: {string.Join(", ", affected.Take(10))}. Review them, then save again to confirm.", acknowledgement); }
        });
    }
    public async Task SetStateAsync(string id, long revision, string commandId, string operation, string actor, CancellationToken ct, DateOnly? seasonStart = null, DateOnly? seasonEnd = null)
    {
        if (!Guid.TryParseExact(commandId, "N", out _) || operation is not ("activate" or "deactivate" or "delete") || string.IsNullOrWhiteSpace(actor))
        {
            throw new ArgumentException("Reload the service and choose a valid action.");
        }

        var record = await persistence.GetAsync(id, ct);
        if (record is null)
        {
            if (operation == "delete")
            {
                return;
            }

            throw new ArgumentException("This service is no longer available.");
        }
        if (seasonStart.HasValue || seasonEnd.HasValue)
        {
            if (operation != "activate" || !SeasonalRental.IsPackage(id) || seasonStart == null || seasonEnd == null || seasonEnd < seasonStart)
            { throw new ArgumentException("Choose a first and last rental date. The last date must be on or after the first."); }
            if (record.SeasonStart != null && record.SeasonEnd >= record.SeasonStart &&
                (record.SeasonStart != seasonStart || record.SeasonEnd != seasonEnd))
            { throw new ArgumentException("Use Edit service to change an existing rental season."); }
            record.SeasonStart = seasonStart;
            record.SeasonEnd = seasonEnd;
        }
        if (operation == "activate" && SeasonalRental.IsPackage(record.Id) && (record.SeasonStart is null || record.SeasonEnd is null || record.SeasonEnd < record.SeasonStart))
        { throw new ArgumentException("Set the rental season before activation."); }
        record.Active = operation == "activate";
        record.Deleted = operation == "delete";
        record.CommandId = commandId;
        record.CommandHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { id, revision, commandId, operation, actor, seasonStart, seasonEnd })));
        record.UpdatedBy = actor;
        record.UpdatedUtc = DateTime.UtcNow;
        await persistence.SaveAsync(record, revision, false, [], ct);
    }
}
