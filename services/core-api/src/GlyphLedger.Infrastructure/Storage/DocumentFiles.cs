using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace GlyphLedger.Infrastructure.Storage;

public static class DocumentFiles
{
    /// <summary>
    /// Removes the files of documents that are already gone from the database, so a failure is logged and not reported.
    /// The documents must have their pages loaded.
    /// </summary>
    public static async Task DeleteBestEffortAsync(
        this IFileStorageService storage,
        IEnumerable<Document> documents,
        ILogger logger)
    {
        foreach (var doc in documents)
        {
            try
            {
                var paths = doc.Pages.Select(p => p.ImageStoredPath).Append(doc.StoredFilePath).Distinct(StringComparer.Ordinal);
                await storage.DeleteDocumentFilesAsync(doc.Id, paths, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Files of deleted document {DocumentId} could not be removed.", doc.Id);
            }
        }
    }
}
