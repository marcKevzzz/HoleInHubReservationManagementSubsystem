using System.Net;
using System.Text.Json;
using HoleInHub.Business.Reservations;

namespace HoleInHub.Web.Integrations;

public sealed class PosCheckoutClient(HttpClient http, IConfiguration configuration) : IPosCheckoutClient, IPosDepositClient, IPosCancellationClient
{
    public bool CanReportCancellations => CancellationPath is not null && Connection() is not null;

    private string? CancellationPath => configuration["PosCheckout:CancellationPath"] is { } path
        && System.Text.RegularExpressions.Regex.IsMatch(path, @"^(/[a-zA-Z0-9_-]+)+\z") ? path : null;
    public async Task<PosBillingStatus> LookupAsync(string reservationId, CancellationToken ct)
    {
        if (Connection() is not { } connection) { return PosBillingStatus.Unavailable; }
        var url = $"{connection.BaseUrl}/reservation-billings/{Uri.EscapeDataString(reservationId)}";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            try
            {
                request.Headers.Add("X-Api-Key", connection.Key);
                using var response = await http.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.NotFound) { return PosBillingStatus.Missing; }
                if (response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500) { continue; }
                if (response.StatusCode != HttpStatusCode.OK) { return PosBillingStatus.Unavailable; }
                var billing = await response.Content.ReadFromJsonAsync<Billing>(ct);
                if (billing?.ExternalId != reservationId || billing.AllPaid is not bool allPaid)
                { return PosBillingStatus.Invalid; }
                return allPaid ? PosBillingStatus.AllPaid : PosBillingStatus.OpenBalance;
            }
            catch (Exception error) when (error is JsonException or NotSupportedException or FormatException)
            {
                return PosBillingStatus.Invalid;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
            {
                // Retry a transient transport failure once, including a POS cold start.
            }
        }
        return PosBillingStatus.Unavailable;
    }

    public async Task<bool> ReportAsync(PosDepositSubmission deposit, CancellationToken ct)
    {
        if (Connection() is not { } connection) { return false; }
        var payload = new
        {
            externalId = deposit.ExternalId,
            source = "reservation",
            customer = new { name = deposit.CustomerName, phone = deposit.CustomerPhone },
            amount = deposit.Amount,
            method = deposit.Method,
            reference = deposit.Reference
        };
        return await PostAsync(connection, "/deposits", payload, ct);
    }

    public Task<bool> ReportAsync(PosCancellationNotice cancellation, CancellationToken ct) =>
        Connection() is { } connection && CancellationPath is { } path
            ? PostAsync(connection, path, new
            {
                cancellation.ExternalId,
                cancellation.Reference,
                cancellation.EventId,
                cancellation.CancelledAt,
                status = "cancelled",
                source = "reservation"
            }, ct, cancellation.EventId)
            : Task.FromResult(false);

    private async Task<bool> PostAsync<T>((string BaseUrl, string Key) connection, string path, T payload,
        CancellationToken ct, string? eventId = null)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, connection.BaseUrl + path)
            {
                Content = JsonContent.Create(payload)
            };
            try
            {
                request.Headers.Add("X-Api-Key", connection.Key);
                if (eventId is not null) { request.Headers.Add("Idempotency-Key", eventId); }
                using var response = await http.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500) { continue; }
                return eventId is null ? response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created
                    : response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent;
            }
            catch (FormatException)
            {
                return false;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
            {
                // Preserve the original event or payment identifiers across retries.
            }
        }
        return false;
    }

    private (string BaseUrl, string Key)? Connection()
    {
        var key = configuration["PosCheckout:ApiKey"];
        return !string.IsNullOrWhiteSpace(key)
            && Uri.TryCreate(configuration["PosCheckout:BaseUrl"], UriKind.Absolute, out var baseUrl)
            && baseUrl.Scheme == Uri.UriSchemeHttps && baseUrl.UserInfo.Length == 0
            && baseUrl.Query.Length == 0 && baseUrl.Fragment.Length == 0
            ? (baseUrl.AbsoluteUri.TrimEnd('/'), key) : null;
    }

    private sealed record Billing(string? ExternalId, bool? AllPaid);
}
