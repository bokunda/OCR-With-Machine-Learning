using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Webhooks;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Background;

/// <summary>Wakes the webhook worker as soon as there is something to send.</summary>
public sealed class WebhookSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already awake.
        }
    }

    public Task WaitAsync(TimeSpan atMost, CancellationToken ct) => _signal.WaitAsync(atMost, ct);
}

/// <summary>Sends waiting webhook deliveries and tries failed ones again, less and less often.</summary>
public sealed class WebhookWorker(
    IServiceScopeFactory scopeFactory,
    WebhookSignal signal,
    ILogger<WebhookWorker> logger) : BackgroundService
{
    private const int BatchSize = 20;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>How long to wait after each failed attempt. After the last one it is given up.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(12)
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanup = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await SendDueAsync(stoppingToken) == BatchSize)
                {
                }

                if (DateTime.UtcNow >= nextCleanup)
                {
                    await RemoveOldAsync(stoppingToken);
                    nextCleanup = DateTime.UtcNow.AddHours(1);
                }

                await signal.WaitAsync(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Sending webhooks failed.");
                await Task.Delay(PollInterval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task<int> SendDueAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        var now = DateTime.UtcNow;
        var due = await db.WebhookDeliveries
            .Include(d => d.Webhook)
            .AsNoTracking()
            .Where(d => d.Status == WebhookDeliveryStatus.Pending && d.NextAttemptAtUtc <= now)
            .OrderBy(d => d.NextAttemptAtUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        await Parallel.ForEachAsync(
            due, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, SendAsync);
        return due.Count;
    }

    private async ValueTask SendAsync(WebhookDelivery delivery, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<WebhookSender>();
        var webhook = delivery.Webhook!;
        var result = await sender.SendAsync(webhook.Url, webhook.Secret, delivery.Event, delivery.Id, delivery.Payload, ct);

        var attempts = delivery.Attempts + 1;
        // An address that is not allowed will not become allowed by waiting.
        var status = result.Error is null ? WebhookDeliveryStatus.Delivered
            : result.Error == "blocked_address" || attempts > RetryDelays.Count ? WebhookDeliveryStatus.Failed
            : WebhookDeliveryStatus.Pending;
        var next = status == WebhookDeliveryStatus.Pending
            ? DateTime.UtcNow + RetryDelays[attempts - 1]
            : delivery.NextAttemptAtUtc;

        // The webhook may have been removed meanwhile; then there is nothing to update.
        await scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>().WebhookDeliveries
            .Where(d => d.Id == delivery.Id)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(d => d.Status, status)
                    .SetProperty(d => d.Attempts, attempts)
                    .SetProperty(d => d.NextAttemptAtUtc, next)
                    .SetProperty(d => d.StatusCode, result.StatusCode)
                    .SetProperty(d => d.Error, result.Error),
                ct);
    }

    private async Task RemoveOldAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var before = DateTime.UtcNow - KeepFor;
        await scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>().WebhookDeliveries
            .Where(d => d.CreatedAtUtc < before)
            .ExecuteDeleteAsync(ct);
    }
}
