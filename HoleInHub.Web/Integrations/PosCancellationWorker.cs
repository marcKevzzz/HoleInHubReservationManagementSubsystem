using HoleInHub.Business.Reservations;

namespace HoleInHub.Web.Integrations;

public sealed class PosCancellationWorker(IServiceScopeFactory scopes, ILogger<PosCancellationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var pos = scope.ServiceProvider.GetRequiredService<PosCheckoutClient>();
                if (!pos.CanReportCancellations) { continue; }
                var reservations = scope.ServiceProvider.GetRequiredService<ReservationService>();
                for (var i = 0; i < 10 && await reservations.DeliverNextPosCancellationAsync(pos, stoppingToken); i++) { }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested
                && HoleInHub.Business.Services.ServiceAvailability.Translate(error) is not null)
            {
                logger.LogWarning("POS cancellation delivery will retry after the database becomes available.");
            }
        }
    }
}
