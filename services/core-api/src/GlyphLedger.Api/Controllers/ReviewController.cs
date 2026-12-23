using GlyphLedger.Api.Hubs;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

/// <summary>The lines the OCR engine was unsure about, across every document the user can open.</summary>
[Route("api/review")]
public sealed class ReviewController(
    GlyphLedgerDbContext db,
    IDocumentLockTracker lockTracker,
    DocumentTextService textService,
    IHubContext<DocumentLockHub> hubContext,
    ILogger<ReviewController> logger) : ApiControllerBase(db, lockTracker)
{
    private const int MaxQueueLength = 200;

    [HttpGet]
    public async Task<ActionResult<ReviewQueueDto>> GetQueue(CancellationToken ct)
    {
        var waiting = Db.OcrLines.AsNoTracking().AccessibleTo(CurrentUserId).AwaitingReview();
        var total = await waiting.CountAsync(ct);
        var rows = await waiting
            .OrderBy(l => l.Confidence)
            .ThenBy(l => l.Id)
            .Take(MaxQueueLength)
            .Select(l => new
            {
                Line = l,
                DocumentName = l.Document!.OriginalFileName,
                FolderName = l.Document.Folder!.Name,
                Page = l.Document.Pages.First(p => p.PageNumber == l.PageNumber)
            })
            .ToListAsync(ct);

        return Ok(new ReviewQueueDto(total, rows
            .Select(r => new ReviewLineDto(
                r.Line.Id,
                r.Line.DocumentId,
                r.DocumentName,
                r.FolderName,
                r.Line.PageNumber,
                r.Line.LineIndex,
                r.Page.Width,
                r.Page.Height,
                $"/api/documents/{r.Line.DocumentId}/pages/{r.Line.PageNumber}/image",
                r.Line.Text,
                r.Line.Confidence,
                new BoundingBoxDto(r.Line.X1, r.Line.Y1, r.Line.X2, r.Line.Y2)))
            .ToList()));
    }

    /// <summary>Marks a line as checked, with the text the reviewer settled on.</summary>
    [HttpPost("{lineId:guid}")]
    public async Task<IActionResult> CheckLine(Guid lineId, [FromBody] ReviewLineRequest request, CancellationToken ct)
    {
        var documentId = await Db.OcrLines
            .Where(l => l.Id == lineId)
            .Select(l => (Guid?)l.DocumentId)
            .SingleOrDefaultAsync(ct);
        if (documentId is null)
        {
            return NotFound(new { message = "This line no longer exists. The document may have been read again." });
        }

        var (doc, problem) = await LoadForEditingAsync(documentId.Value, ct);
        if (doc is null)
        {
            return problem!;
        }

        var line = doc.Lines.Single(l => l.Id == lineId);
        line.IsReviewed = true;
        if (DocumentTextService.SetText(line, request.Text))
        {
            doc.UpdatedAtUtc = DateTime.UtcNow;
            try
            {
                await textService.ReclassifyAsync(doc, ct);
            }
            catch (HttpRequestException ex)
            {
                // The reviewer's text matters more than a refreshed guess about the type.
                logger.LogWarning(ex, "Saved a correction for document {DocumentId} without re-classifying it.", doc.Id);
            }
        }

        await Db.SaveChangesAsync(ct);
        await hubContext.Clients.Group(DocumentLockHub.GroupName(doc.Id))
            .SendAsync("DocumentUpdated", DocumentPipelineMapper.ToDetailDto(doc, LockTracker), ct);
        return NoContent();
    }

    [HttpGet("accuracy")]
    public async Task<ActionResult<ReadingAccuracyDto>> GetAccuracy(CancellationToken ct)
    {
        var accessible = Db.OcrLines.AsNoTracking().AccessibleTo(CurrentUserId);
        var checkedLines = await accessible
            .Where(l => l.IsReviewed)
            .Select(l => new { l.OriginalText, l.Text })
            .ToListAsync(ct);

        return Ok(new ReadingAccuracyDto(
            checkedLines.Count,
            checkedLines.Count(l => l.OriginalText != l.Text),
            ReadingAccuracy.Measure(checkedLines.Select(l => (l.OriginalText, l.Text)).ToList()),
            await accessible.AwaitingReview().CountAsync(ct)));
    }
}
