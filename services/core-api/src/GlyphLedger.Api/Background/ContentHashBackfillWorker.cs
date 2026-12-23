using GlyphLedger.Application.Interfaces;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Background;

/// <summary>Gives documents uploaded before duplicates were recognized their content hash, once after startup.</summary>
public sealed class ContentHashBackfillWorker(
    IServiceScopeFactory scopeFactory,
    IFileStorageService fileStorage,
    ILogger<ContentHashBackfillWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GlyphLedgerDbContext>();
            var waiting = await db.Documents
                .Where(d => d.ContentHash == null)
                .Select(d => new { d.Id, d.StoredFilePath })
                .ToListAsync(stoppingToken);

            foreach (var doc in waiting)
            {
                await using var original = await fileStorage.OpenReadAsync(doc.StoredFilePath, stoppingToken);
                if (original is null)
                {
                    continue;
                }

                var hash = await ContentHasher.HashAsync(original, stoppingToken);
                await db.Documents
                    .Where(d => d.Id == doc.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(d => d.ContentHash, hash), stoppingToken);
            }
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Hashing older documents failed; it continues after the next start.");
        }
    }
}
