using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace HoleInHub.Web.Integrations;

public sealed class IntegrationRateLimitOptions
{
    public const string SectionName = "IntegrationRateLimits";

    [Range(1, int.MaxValue)]
    public int MaxConcurrentRequests { get; set; } = 8;

    [Range(1, int.MaxValue)]
    public int RequestsPerMinutePerKey { get; set; } = 120;
}

public sealed class IntegrationConcurrencyPolicy(IOptions<IntegrationRateLimitOptions> options) : IRateLimiterPolicy<string>
{
    public const string Name = "integration-concurrency";

    public Func<OnRejectedContext, CancellationToken, ValueTask> OnRejected => RejectAsync;

    public RateLimitPartition<string> GetPartition(HttpContext context) =>
        RateLimitPartition.GetConcurrencyLimiter(Name, _ => new ConcurrencyLimiterOptions
        {
            PermitLimit = options.Value.MaxConcurrentRequests,
            QueueLimit = 0
        });

    private static async ValueTask RejectAsync(OnRejectedContext context, CancellationToken ct)
    {
        var response = context.HttpContext.Response;
        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        response.Headers.CacheControl = "no-store";
        response.Headers.RetryAfter = "2";
        await response.WriteAsJsonAsync(new { message = "The integration API is busy. Try again shortly." }, ct);
    }
}

public sealed class IntegrationKeyRateLimiter(IOptions<IntegrationRateLimitOptions> options) : IDisposable
{
    // shortcut: quotas are local to one Web process, move them to a shared gateway when running multiple Web instances.
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(keyId =>
        RateLimitPartition.GetFixedWindowLimiter(keyId, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.Value.RequestsPerMinutePerKey,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    public RateLimitLease AttemptAcquire(string verifiedKeyId) => _limiter.AttemptAcquire(verifiedKeyId);

    public void Dispose() => _limiter.Dispose();
}
