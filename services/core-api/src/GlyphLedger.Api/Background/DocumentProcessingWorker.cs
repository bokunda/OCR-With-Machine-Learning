using GlyphLedger.Api.Hubs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Background;

/// <summary>Reads queued documents one at a time, because OCR already uses every CPU core.</summary>
public sealed class DocumentProcessingWorker(
    DocumentProcessingQueue queue,
    IServiceScopeFactory scopeFactory,
    IDocumentLockTracker lockTracker,
    IHubContext<DocumentLockHub> hubContext,
    WebhookSignal webhookSignal,
    ILogger<DocumentProcessingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunSafelyAsync(RequeueUnfinishedAsync, "Finding unfinished documents", stoppingToken);

        await foreach (var documentId in queue.ReadAllAsync(stoppingToken))
        {
            await RunSafelyAsync(ct => ProcessAsync(documentId, ct), $"Processing document {documentId}", stoppingToken);
        }
    }

    private async Task RequeueUnfinishedAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        var unfinished = await db.Documents
            .Where(d => d.Status == DocumentStatus.Pending || d.Status == DocumentStatus.Processing)
            .OrderBy(d => d.CreatedAtUtc)
            .Select(d => d.Id)
            .ToListAsync(ct);
        unfinished.ForEach(queue.Enqueue);
    }

    private async Task ProcessAsync(Guid documentId, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        if (!await scope.ServiceProvider.GetRequiredService<DocumentProcessor>().ProcessAsync(documentId, ct))
        {
            return;
        }

        webhookSignal.Notify();
        var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
        db.ChangeTracker.Clear();
        var doc = await db.Documents
            .AsNoTracking()
            .Include(d => d.Folder!.CustomFields)
            .Include(d => d.UploadedByUser)
            .Include(d => d.Pages)
            .Include(d => d.Lines)
            .AsSplitQuery()
            .SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is not null)
        {
            await hubContext.Clients.Group(DocumentLockHub.GroupName(documentId))
                .SendAsync("DocumentUpdated", DocumentPipelineMapper.ToDetailDto(doc, lockTracker), ct);
        }
    }

    /// <summary>One bad document or a database hiccup must not stop the worker.</summary>
    private async Task RunSafelyAsync(Func<CancellationToken, Task> work, string description, CancellationToken ct)
    {
        try
        {
            await work(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "{Description} failed.", description);
        }
    }
}
