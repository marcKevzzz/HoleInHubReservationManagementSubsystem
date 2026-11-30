using HoleInHub.Business.Reservations;
using System.Net;
using System.Text.Json;

namespace HoleInHub.Web.Integrations;

public sealed class PosCheckoutClient(HttpClient http, IConfiguration configuration) : IPosCheckoutClient
{
    public async Task<PosCheckoutEvidence> LookupAsync(string reservationId, CancellationToken ct)
    {
        const string placeholder = "{reservationId}";
        var template = configuration["PosCheckout:LookupUrl"];
        var key = configuration["PosCheckout:ApiKey"];
        if (template is null || !template.Contains(placeholder, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(key)
            || !Uri.TryCreate(template.Replace(placeholder, Uri.EscapeDataString(reservationId), StringComparison.Ordinal),
                UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0)
        {
            return Failure("unavailable");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Api-Key", key);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) { return Failure("missing"); }
            if (!response.IsSuccessStatusCode) { return Failure("unavailable"); }
            return await response.Content.ReadFromJsonAsync<PosCheckoutEvidence>(ct) ?? Failure("invalid");
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Failure("unavailable");
        }
    }

    private static PosCheckoutEvidence Failure(string status) => new(null, status, null, null, null);
}
