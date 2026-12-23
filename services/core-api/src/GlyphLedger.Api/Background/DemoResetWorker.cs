using GlyphLedger.Infrastructure.Seeding;

namespace GlyphLedger.Api.Background;

/// <summary>Puts the shared demo account back to its starting state every DemoSeed:ResetHours. Zero turns it off.</summary>
public sealed class DemoResetWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DemoResetWorker> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var resetHours = configuration.GetValue("DemoSeed:ResetHours", 0.0);
        if (resetHours <= 0 || !configuration.GetValue("DemoSeed:Enabled", true))
        {
            return;
        }

        using var timer = new PeriodicTimer(CheckInterval);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>()
                    .ResetIfOlderThanAsync(TimeSpan.FromHours(resetHours), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Resetting the demo account failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
