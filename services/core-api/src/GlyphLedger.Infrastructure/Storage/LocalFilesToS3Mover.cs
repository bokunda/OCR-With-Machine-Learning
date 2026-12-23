using GlyphLedger.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GlyphLedger.Infrastructure.Storage;

/// <summary>
/// Moves files that were stored on disk before the switch to S3. Only files that documents still use are moved, and a
/// document's local copies are removed after all of them are in the bucket, so an interrupted move simply continues.
/// </summary>
public sealed class LocalFilesToS3Mover(
    GlyphLedgerDbContext db,
    LocalFileStorageService local,
    S3FileStorageService s3,
    ILogger<LocalFilesToS3Mover> logger)
{
    public async Task MoveAsync(CancellationToken ct)
    {
        if (!local.HasFiles)
        {
            return;
        }

        var documents = await db.Documents
            .AsNoTracking()
            .Select(d => new { d.Id, d.StoredFilePath, PagePaths = d.Pages.Select(p => p.ImageStoredPath).ToList() })
            .ToListAsync(ct);
        var moved = 0;
        foreach (var document in documents)
        {
            var movedPaths = new List<string>();
            foreach (var path in document.PagePaths.Append(document.StoredFilePath).Distinct(StringComparer.Ordinal))
            {
                await using var content = await local.OpenReadAsync(path, ct);
                if (content is not null)
                {
                    await s3.UploadAsync(path, content, ct);
                    movedPaths.Add(path);
                }
            }

            if (movedPaths.Count > 0)
            {
                await local.DeleteDocumentFilesAsync(document.Id, movedPaths, ct);
                moved += movedPaths.Count;
            }
        }

        if (moved > 0)
        {
            logger.LogInformation("Moved {Count} files from disk to the S3 bucket.", moved);
        }
    }
}
