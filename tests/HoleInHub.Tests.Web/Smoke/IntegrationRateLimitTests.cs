using System.Net;
using HoleInHub.Business.Services;
using HoleInHub.Data.Context;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HoleInHub.Tests.Web.Smoke;

[Trait("Category", "Integration")]
public sealed class IntegrationRateLimitTests
{
    [Fact]
    public async Task PausedKeyAdvisesBackoffAndRestartsWithTheSameCredentials()
    {
        var database = "test_integration_pause_" + Guid.NewGuid().ToString("N");
        var catalog = new ControlledCatalog();
        catalog.Release.SetResult();
        await using var factory = Factory(database, catalog, concurrent: 8, requestsPerMinute: 1);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var scope = factory.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
        var mongo = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            var key = await access.IssueAsync("POS", 30, [IntegrationAccess.ReadRates], default);
            var other = await access.IssueAsync("Ordering", 30, [IntegrationAccess.ReadRates], default);
            var id = key[..32];
            Assert.True(await access.SetPauseAsync(id, TimeSpan.FromMinutes(15), default));

            using var paused = await GetAsync(client, "/api/v1/service-rates", key);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, paused.StatusCode);
            Assert.InRange(paused.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 850, 900);
            Assert.Contains("api_key_paused", await paused.Content.ReadAsStringAsync());
            Assert.False(catalog.Entered.Task.IsCompleted);
            var request = Assert.Single((await access.LogsAsync(id, 1, default)).Items);
            Assert.True(request.KeyPaused);
            Assert.Equal(503, request.Status);
            using var invalid = await GetAsync(client, "/api/v1/service-rates", id + "." + new string('0', 64));
            Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
            using var unaffected = await GetAsync(client, "/api/v1/service-rates", other);
            Assert.Equal(HttpStatusCode.OK, unaffected.StatusCode);

            Assert.True(await access.SetPauseAsync(id, null, default));
            using var resumed = await GetAsync(client, "/api/v1/service-rates", key);
            Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        }
        finally { await mongo.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task VerifiedKeysHaveIndependentLimitsAcrossApiRoutes()
    {
        var database = "test_integration_quota_" + Guid.NewGuid().ToString("N");
        var catalog = new ControlledCatalog();
        catalog.Release.SetResult();
        await using var factory = Factory(database, catalog, concurrent: 8, requestsPerMinute: 1);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var scope = factory.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
        var mongo = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        try
        {
            var firstKey = await access.IssueAsync("POS", 30, [IntegrationAccess.ReadRates, IntegrationAccess.ReadServices], default);
            var secondKey = await access.IssueAsync("Ordering", 30, [IntegrationAccess.ReadRates], default);
            using var forbidden = await GetAsync(client, "/api/v1/services/Regular/details", firstKey);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var first = await GetAsync(client, "/api/v1/service-rates", firstKey);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            using var limited = await GetAsync(client, "/api/v1/services", firstKey);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.InRange(limited.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 1, 60);
            using var second = await GetAsync(client, "/api/v1/service-rates", secondKey);
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        }
        finally { await mongo.Client.DropDatabaseAsync(database); }
    }

    [Fact]
    public async Task SaturatedApiRejectsImmediatelyAndLivenessRemainsAvailable()
    {
        var database = "test_integration_capacity_" + Guid.NewGuid().ToString("N");
        var catalog = new ControlledCatalog();
        await using var factory = Factory(database, catalog, concurrent: 1, requestsPerMinute: 120);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var scope = factory.Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<IntegrationAccess>();
        var mongo = scope.ServiceProvider.GetRequiredService<IMongoDbContext>();
        Task<HttpResponseMessage>? held = null;
        try
        {
            var key = await access.IssueAsync("POS", 30, [IntegrationAccess.ReadRates, IntegrationAccess.ReadServices], default);
            held = GetAsync(client, "/api/v1/service-rates", key);
            await catalog.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));

            using var busy = await GetAsync(client, "/api/v1/services", key).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(2), busy.Headers.RetryAfter?.Delta);
            Assert.True(busy.Headers.CacheControl?.NoStore);
            using var health = await client.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);

            catalog.Release.SetResult();
            using var completed = await held;
            held = null;
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
            using var next = await GetAsync(client, "/api/v1/services", key);
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        }
        finally
        {
            catalog.Release.TrySetResult();
            try
            {
                if (held is not null) { (await held).Dispose(); }
            }
            finally { await mongo.Client.DropDatabaseAsync(database); }
        }
    }

    private static WebApplicationFactory<Program> Factory(string database, ControlledCatalog catalog, int concurrent, int requestsPerMinute)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseEnvironment("Testing")
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MongoDb:ConnectionString"] = "mongodb://localhost:27017/?replicaSet=rs0",
                ["MongoDb:DatabaseName"] = database,
                ["Smtp:Host"] = "",
                ["IntegrationRateLimits:MaxConcurrentRequests"] = concurrent.ToString(),
                ["IntegrationRateLimits:RequestsPerMinutePerKey"] = requestsPerMinute.ToString()
            }))
            .ConfigureServices(services => services.AddSingleton<IServiceCatalog>(catalog)));

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Api-Key", key);
        return await client.SendAsync(request);
    }

    private sealed class ControlledCatalog : IServiceCatalog
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<ServiceCatalogItem>> GetActiveAsync(CancellationToken ct)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return [];
        }
    }
}
