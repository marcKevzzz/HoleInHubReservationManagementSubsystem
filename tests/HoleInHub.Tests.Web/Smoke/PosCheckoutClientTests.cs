using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HoleInHub.Business.Reservations;
using HoleInHub.Web.Integrations;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

public sealed class PosCheckoutClientTests
{
    [Theory]
    [InlineData(200, "booking-id", true, PosBillingStatus.AllPaid, 1)]
    [InlineData(200, "booking-id", false, PosBillingStatus.OpenBalance, 1)]
    [InlineData(200, "booking-id", null, PosBillingStatus.Invalid, 1)]
    [InlineData(200, "different-booking", true, PosBillingStatus.Invalid, 1)]
    [InlineData(404, null, null, PosBillingStatus.Missing, 1)]
    [InlineData(401, null, null, PosBillingStatus.Unavailable, 1)]
    [InlineData(429, null, null, PosBillingStatus.Unavailable, 1)]
    [InlineData(503, null, null, PosBillingStatus.Unavailable, 2)]
    public async Task MapsBillingResponseAndRetriesTransientFailures(int code, string? externalId, bool? allPaid,
        PosBillingStatus expected, int attempts)
    {
        using var handler = new BillingHandler(_ => new HttpResponseMessage((HttpStatusCode)code)
        {
            Content = JsonContent.Create(new { externalId, allPaid, paid = true })
        });
        using var http = new HttpClient(handler);
        var client = new PosCheckoutClient(http, Configuration());
        Assert.Equal(expected, await client.LookupAsync("booking-id", default));
        Assert.Equal(attempts, handler.Attempts);
    }

    [Fact]
    public async Task RetriesOnceAfterATimeout()
    {
        using var handler = new BillingHandler(attempt => attempt == 1
            ? throw new TaskCanceledException()
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { externalId = "booking-id", allPaid = true })
            });
        using var http = new HttpClient(handler);
        var client = new PosCheckoutClient(http, Configuration());
        Assert.Equal(PosBillingStatus.AllPaid, await client.LookupAsync("booking-id", default));
        Assert.Equal(2, handler.Attempts);
    }

    [Theory]
    [InlineData(201, true, 1)]
    [InlineData(200, true, 1)]
    [InlineData(403, false, 1)]
    [InlineData(409, false, 1)]
    [InlineData(503, false, 2)]
    public async Task PostsExactReceiptToPosAndOnlyRetriesTransientStatus(int status, bool sent, int attempts)
    {
        using var handler = new DepositHandler((HttpStatusCode)status);
        using var http = new HttpClient(handler);
        var client = new PosCheckoutClient(http, Configuration());
        Assert.Equal(sent, await client.ReportAsync(new PosDepositSubmission("exact-api-id", "Test Player", "09123456789", 123.45m, "GCash", "receipt-1"), default));
        Assert.Equal(attempts, handler.Payloads.Count);
        Assert.Single(handler.Payloads.Distinct());
        using var json = JsonDocument.Parse(handler.Payloads[0]);
        var body = json.RootElement;
        Assert.Equal("exact-api-id", body.GetProperty("externalId").GetString());
        Assert.Equal("reservation", body.GetProperty("source").GetString());
        Assert.Equal(123.45m, body.GetProperty("amount").GetDecimal());
        Assert.Equal("GCash", body.GetProperty("method").GetString());
        Assert.Equal("receipt-1", body.GetProperty("reference").GetString());
        Assert.Equal("Test Player", body.GetProperty("customer").GetProperty("name").GetString());
        Assert.Equal("09123456789", body.GetProperty("customer").GetProperty("phone").GetString());
    }

    [Theory]
    [InlineData("/reservation-cancellations", 204, true, 1)]
    [InlineData("/reservation-cancellations", 503, false, 2)]
    [InlineData(null, 204, false, 0)]
    [InlineData("//unapproved.example.test", 204, false, 0)]
    public async Task ReportsCancellationWithStableEventAndNoRefundInstruction(string? path, int status, bool sent, int attempts)
    {
        using var handler = new DepositHandler((HttpStatusCode)status, "/reservation-cancellations", "reservation-cancelled:exact-id");
        using var http = new HttpClient(handler);
        var client = new PosCheckoutClient(http, Configuration(path));
        var time = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);
        Assert.Equal(sent, await client.ReportAsync(new PosCancellationNotice("exact-id", "HIH-BOOKING", "reservation-cancelled:exact-id", time), default));
        Assert.Equal(attempts, handler.Payloads.Count);
        if (attempts == 0) { return; }
        using var json = JsonDocument.Parse(Assert.Single(handler.Payloads.Distinct()));
        var body = json.RootElement;
        Assert.Equal("exact-id", body.GetProperty("externalId").GetString());
        Assert.Equal("cancelled", body.GetProperty("status").GetString());
        Assert.Equal(time, body.GetProperty("cancelledAt").GetDateTime());
        Assert.Equal("reservation-cancelled:exact-id", body.GetProperty("eventId").GetString());
        Assert.False(body.TryGetProperty("amount", out _));
    }

    private static IConfiguration Configuration(string? cancellationPath = null) => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["PosCheckout:BaseUrl"] = "https://pos.example.test/api/v1/",
            ["PosCheckout:ApiKey"] = "synthetic-test-key",
            ["PosCheckout:CancellationPath"] = cancellationPath
        }).Build();

    private sealed class BillingHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Attempts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://pos.example.test/api/v1/reservation-billings/booking-id", request.RequestUri?.AbsoluteUri);
            Assert.Equal("synthetic-test-key", Assert.Single(request.Headers.GetValues("X-Api-Key")));
            return Task.FromResult(respond(++Attempts));
        }
    }

    private sealed class DepositHandler(HttpStatusCode status, string path = "/deposits", string? idempotencyKey = null) : HttpMessageHandler
    {
        public List<string> Payloads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://pos.example.test/api/v1" + path, request.RequestUri?.AbsoluteUri);
            Assert.Equal("synthetic-test-key", Assert.Single(request.Headers.GetValues("X-Api-Key")));
            if (idempotencyKey is not null) { Assert.Equal(idempotencyKey, Assert.Single(request.Headers.GetValues("Idempotency-Key"))); }
            Payloads.Add(await request.Content!.ReadAsStringAsync(ct));
            return new(status);
        }
    }
}
