using System.Net;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GlyphLedger.Infrastructure.Documents;

/// <summary>Reads one waiting document and stores its pages, lines and classification.</summary>
public sealed class DocumentProcessor(
    GlyphLedgerDbContext db,
    IFileStorageService fileStorage,
    IAiEngineClient aiClient,
    IConfiguration configuration,
    ILogger<DocumentProcessor> logger)
{
    private const int MaxAttempts = 3;

    /// <returns>False when the document is gone or was already read.</returns>
    public async Task<bool> ProcessAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null || doc.Status is not (DocumentStatus.Pending or DocumentStatus.Processing))
        {
            return false;
        }

        doc.Status = DocumentStatus.Processing;
        await db.SaveChangesAsync(ct);

        List<DocumentPage> newPages = [];
        try
        {
            var result = await AnalyzeAsync(doc, ct);
            (newPages, var newLines) = await DocumentPipelineMapper.BuildPagesAndApplyAnalysisAsync(
                doc, result, doc.StoredFilePath, fileStorage, ct);
            doc.UpdatedAtUtc = DateTime.UtcNow;

            // Pages and lines are swapped in one transaction, so a failed reading never leaves the document empty.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.OcrLines.Where(l => l.DocumentId == documentId).ExecuteDeleteAsync(ct);
            await db.DocumentPages.Where(p => p.DocumentId == documentId).ExecuteDeleteAsync(ct);
            db.DocumentPages.AddRange(newPages);
            db.OcrLines.AddRange(newLines);
            await WebhookOutbox.StageAsync(db, WebhookOutbox.DocumentReady, doc, doc.Status, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            db.ChangeTracker.Clear();
            if (!await db.Documents.AnyAsync(d => d.Id == documentId, ct))
            {
                logger.LogInformation("Document {DocumentId} was deleted while it was being read.", documentId);
                await fileStorage.DeleteDocumentFilesAsync(
                    documentId, newPages.Select(p => p.ImageStoredPath), CancellationToken.None);
                return false;
            }

            logger.LogError(ex, "Reading document {DocumentId} failed.", documentId);
            await MarkFailedAsync(documentId, DescribeFailure(ex), ct);
            return true;
        }
    }

    private async Task<AiAnalyzeResult> AnalyzeAsync(Document doc, CancellationToken ct)
    {
        var retryDelay = TimeSpan.FromSeconds(configuration.GetValue("Processing:RetryDelaySeconds", 5));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var original = await fileStorage.OpenReadAsync(doc.StoredFilePath, ct)
                    ?? throw new FileNotFoundException("The original file is missing from storage.");
                return await aiClient.AnalyzeDocumentAsync(original, doc.OriginalFileName, doc.LanguageHint, doc.ConfirmedType, ct);
            }
            catch (HttpRequestException ex) when (ex.StatusCode != HttpStatusCode.BadRequest && attempt < MaxAttempts)
            {
                logger.LogWarning(ex, "Attempt {Attempt} to read document {DocumentId} failed; retrying.", attempt, doc.Id);
                await Task.Delay(retryDelay, ct);
            }
        }
    }

    /// <summary>A document that was read before stays usable; only one with nothing to show becomes Failed.</summary>
    private async Task MarkFailedAsync(Guid documentId, string message, CancellationToken ct)
    {
        var status = await db.DocumentPages.AnyAsync(p => p.DocumentId == documentId, ct)
            ? DocumentStatus.Ready
            : DocumentStatus.Failed;
        await db.Documents
            .Where(d => d.Id == documentId)
            .ExecuteUpdateAsync(
                set => set.SetProperty(d => d.Status, status).SetProperty(d => d.ErrorMessage, message),
                ct);
        if (await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == documentId, ct) is { } doc)
        {
            await WebhookOutbox.StageAsync(db, WebhookOutbox.DocumentFailed, doc, status, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    private static string DescribeFailure(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest } =>
            "This file could not be read. It may be corrupt or password-protected.",
        FileNotFoundException => "The original file is missing, so it could not be read.",
        IOException => "The file storage did not answer. Try reading it again in a moment.",
        _ => "The reading service did not answer. Try reading it again in a moment."
    };
}
