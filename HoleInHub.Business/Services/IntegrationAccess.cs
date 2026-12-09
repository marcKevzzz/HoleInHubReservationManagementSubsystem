using System.Security.Cryptography;
using System.Text;
using HoleInHub.Data.Integrations;

namespace HoleInHub.Business.Services;

public sealed record KeySummary(string Id, string Name, string[] Permissions, DateTime ExpiresUtc, bool Revoked, string Subsystem)
{
    public DateTime? PausedUntilUtc { get; init; }
}
public sealed record IntegrationKeyCheck(int Status, string? Caller, int? RetryAfterSeconds = null);
public sealed record IntegrationPermission(string Group, string Code, string Label, string Description, bool Live = false);
public sealed record RequestSummary(string Id, string? KeyId, string Route, int Status, DateTime AtUtc, long DurationMs)
{
    public string? KeyName { get; init; }
    public bool KeyPaused { get; init; }
}
public sealed record RequestLogPage(RequestSummary[] Items, string? Key, int Page, bool HasMore);
public sealed class IntegrationAccess(IntegrationStore store, TimeProvider clock)
{
    public const string AuthenticateOrdering = "ordering.sign-in";
    public const string WriteSettlements = "settlements.write";
    public const string WriteDeposits = "deposits.write";
    public const string CreateCustomers = "customers.create";
    public const string ReadOrderingProfile = "ordering.profile.read";
    public const string ReadCustomerProfile = "customer-profile.read";
    public const string ReadServices = "services.read";
    public const string CreateServices = "services.create";
    public const string UpdateRates = "rates.update";
    public const string UpdateServices = "services.update";
    public const string PublishServices = "services.publish";
    public const string ReadReservations = "reservations.read";
    public const string ReadReservedBays = "reserved-bays.read";
    public const string ReadBays = "bays.read";
    public const string ReadCoachAvailability = "coach-availability.read";
    public static IReadOnlyList<IntegrationPermission> Catalog { get; } = [
        new("Service catalog", ReadServices, "Service details", "Read active offers and booking types.", true),
        new("Service catalog", ReadRates, "Service rates", "Read displayed rates for active services.", true),
        new("Service catalog", CreateServices, "Create services", "Add unpublished offerings to the catalog.", true),
        new("Service catalog", UpdateServices, "Edit service details", "Change titles, summaries and descriptions.", true),
        new("Service catalog", UpdateRates, "Edit rates", "Update the base PHP rate for an existing service.", true),
        new("Service catalog", PublishServices, "Manage publication", "Publish or withdraw an offering.", true),
        new("Reservations", ReadReservations, "Reservations", "Read booking schedules and status.", true),
        new("Reservations", ReadReservedBays, "Reserved bays", "Read bay assignments for a booking.", true),
        new("Venue resources", ReadBays, "Bay resources", "Read the venue bay directory.", true),
        new("Venue resources", ReadCoachAvailability, "Coach availability", "Find available coaches for an individual coaching session.", true),
        new("Settlement", WriteDeposits, "Verify deposits", "Submit whole-shop deposit verification.", true),
        new("POS checkout", WriteSettlements, "Confirm final settlement", "Confirm that POS has settled all bills linked to a reservation.", true),
        new("Authentication", AuthenticateOrdering, "Customer sign-in", "Exchange a customer-approved sign-in code.", true),
        new("Authentication", ReadOrderingProfile, "Full customer profile", "Read a customer's saved profile and photo after separate approval.", true),
        new("Customers", CreateCustomers, "Add customers", "Add customer contact profiles.", true),
        new("Customers", ReadCustomerProfile, "Customer details", "Read the contact details a signed-in customer agrees to share.", true)
    ];
    public static bool ValidPermissions(string[] permissions) => permissions.Length > 0 && permissions.All(p => Catalog.Any(scope => scope.Code == p));
    public const string ReadRates = "rates.read";
    public async Task<string?> ProfileRecipientAsync(string keyId, CancellationToken ct, bool full = false)
    {
        if (!Guid.TryParseExact(keyId, "N", out _)) { return null; }
        var key = await store.FindAsync(keyId, ct);
        return key is not null && !key.Revoked && key.ExpiresUtc > clock.GetUtcNow().UtcDateTime
            && key.Permissions.Contains(full ? ReadOrderingProfile : ReadCustomerProfile) ? key.Name : null;
    }
    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
    public async Task<string> IssueAsync(string name, int days, string[] permissions, CancellationToken ct)
        => await TryIssueAsync(name, days, permissions, Guid.NewGuid().ToString("N"), ct)
            ?? throw new InvalidOperationException("Could not allocate a key ID.");

    public Task<string?> IssueForSubmissionAsync(string actor, Guid submission, string name, int days, string[] permissions, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actor) || submission == Guid.Empty) { throw new ArgumentException("Missing issuance identity."); }
        var id = Convert.ToHexStringLower(Digest(actor + ":" + submission.ToString("N")).AsSpan(0, 16));
        return TryIssueAsync(name, days, permissions, id, ct);
    }

    private async Task<string?> TryIssueAsync(string name, int days, string[] permissions, string id, CancellationToken ct)
    {
        if (!ValidPermissions(permissions)) { throw new ArgumentException("Unknown or missing permission.", nameof(permissions)); }
        var secret = id + "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var inserted = await store.TryAddAsync(new(id, name.Trim(), Convert.ToHexString(Digest(secret)), permissions.Distinct().ToArray(), clock.GetUtcNow().UtcDateTime.AddDays(days), false) { Subsystem = string.Empty }, ct);
        return inserted ? secret : null;
    }
    public async Task<IntegrationKeyCheck> CheckAsync(string token, string permission, CancellationToken ct)
    {
        if (token.Length != 97 || token[32] != '.') { return new(401, null); }
        var key = await store.FindAsync(token[..32], ct);
        if (key == null || !CryptographicOperations.FixedTimeEquals(Digest(token), Convert.FromHexString(key.Digest))) { return new(401, null); }
        var now = clock.GetUtcNow().UtcDateTime;
        if (key.Revoked || key.ExpiresUtc <= now) { return new(401, key.Id); }
        if (!key.Permissions.Contains(permission)) { return new(403, key.Id); }
        if (key.PausedUntilUtc is { } until && until > now)
        { return new(503, key.Id, (int)Math.Ceiling((until - now).TotalSeconds)); }
        return new(200, key.Id);
    }
    public async Task<KeySummary[]> KeysAsync(CancellationToken ct) => (await store.ListAsync(ct))
        .Select(k => new KeySummary(k.Id, k.Name, k.Permissions, k.ExpiresUtc, k.Revoked, k.Subsystem) { PausedUntilUtc = k.PausedUntilUtc }).ToArray();

    public Task<bool> SetPauseAsync(string id, TimeSpan? duration, CancellationToken ct)
    {
        if (!Guid.TryParseExact(id, "N", out _) || duration <= TimeSpan.Zero || duration > TimeSpan.FromDays(1))
        { return Task.FromResult(false); }
        var now = clock.GetUtcNow().UtcDateTime;
        return store.SetPauseAsync(id, now, duration is { } pause ? now.Add(pause) : null, ct);
    }
    public Task DeleteAsync(string id, CancellationToken ct) => store.DeleteAsync(id, ct);
    public async Task<RequestLogPage> LogsAsync(string? key, int page, CancellationToken ct)
    {
        const int pageSize = 20;
        page = Math.Clamp(page, 1, int.MaxValue / pageSize);
        var logs = await store.LogsAsync(key, (page - 1) * pageSize, pageSize + 1, ct);
        var items = logs.Take(pageSize).ToArray();
        var ids = items.Select(r => r.KeyId).OfType<string>().Distinct().ToArray();
        Dictionary<string, string> names = ids.Length == 0 ? [] : await store.LogKeyNamesAsync(ids, ct);
        return new(items.Select(r => new RequestSummary(r.Id, r.KeyId, r.Route, r.Status, r.AtUtc, r.DurationMs)
        {
            KeyName = r.KeyId is null ? null : names.GetValueOrDefault(r.KeyId),
            KeyPaused = r.KeyPaused
        }).ToArray(), key, page, logs.Count > pageSize);
    }
    public Task LogAsync(RequestSummary r, CancellationToken ct) =>
        store.LogAsync(new(r.Id, r.KeyId, r.Route, r.Status, r.AtUtc, r.DurationMs) { KeyPaused = r.KeyPaused }, ct);
}




