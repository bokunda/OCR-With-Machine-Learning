using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

[Route("api")]
public sealed class ExportController(
    GlyphLedgerDbContext db,
    IDocumentLockTracker lockTracker,
    IFileStorageService fileStorage,
    IAiEngineClient aiClient,
    ILogger<ExportController> logger) : ApiControllerBase(db, lockTracker)
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [HttpGet("documents/{id:guid}/export")]
    public async Task<IActionResult> ExportDocument(Guid id, [FromQuery] string format = "json", CancellationToken ct = default)
    {
        var normalizedFormat = format.Trim().ToLowerInvariant();
        if (normalizedFormat is not ("json" or "md" or "txt" or "pdf" or "xlsx"))
        {
            return BadRequest(ApiErrors.ExportFormat);
        }

        var doc = await FullDocuments().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null)
        {
            return NotFound();
        }

        var detail = DocumentPipelineMapper.ToDetailDto(doc, LockTracker);
        var baseName = SafeFileName(Path.GetFileNameWithoutExtension(doc.OriginalFileName), "document");
        if (normalizedFormat == "pdf")
        {
            return await ExportPdfAsync(doc, detail, $"{baseName}.pdf", ct);
        }

        if (normalizedFormat == "xlsx")
        {
            return detail.Pages.All(p => p.Tables.Count == 0)
                ? Conflict(ApiErrors.NoTables)
                : File(DocumentExporter.ToTablesXlsx(detail), XlsxContentType, $"{baseName}.xlsx");
        }

        var (content, contentType) = normalizedFormat switch
        {
            "txt" => (DocumentExporter.ToPlainText(detail), "text/plain; charset=utf-8"),
            "md" => (DocumentExporter.ToMarkdown(detail), "text/markdown; charset=utf-8"),
            _ => (JsonSerializer.Serialize(detail, ExportJsonOptions), "application/json")
        };
        return File(Encoding.UTF8.GetBytes(content), contentType, $"{baseName}.{normalizedFormat}");
    }

    private async Task<IActionResult> ExportPdfAsync(
        Document doc,
        DocumentDetailDto detail,
        string fileName,
        CancellationToken ct)
    {
        if (doc.Pages.Count == 0)
        {
            return Conflict(ApiErrors.PdfNotRead);
        }

        try
        {
            await using var original = await fileStorage.OpenReadAsync(doc.StoredFilePath, ct);
            return original is null
                ? NotFound(ApiErrors.OriginalMissing)
                : File(
                    await aiClient.BuildSearchablePdfAsync(original, doc.OriginalFileName, detail.Pages, ct),
                    "application/pdf",
                    fileName);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Building the PDF of document {DocumentId} failed.", doc.Id);
            return StatusCode(StatusCodes.Status502BadGateway, ApiErrors.PdfFailed);
        }
    }

    [HttpGet("folders/{id:guid}/export")]
    public async Task<IActionResult> ExportFolder(Guid id, [FromQuery] string format = "xlsx", CancellationToken ct = default)
    {
        var normalizedFormat = format.Trim().ToLowerInvariant();
        if (normalizedFormat is not ("csv" or "xlsx"))
        {
            return BadRequest(ApiErrors.FolderExportFormat);
        }

        var folderName = await Db.Folders
            .AccessibleTo(CurrentUserId)
            .Where(f => f.Id == id)
            .Select(f => f.Name)
            .SingleOrDefaultAsync(ct);
        if (folderName is null)
        {
            return NotFound(ApiErrors.FolderNotFound);
        }

        // The table holds fields, not text, so pages and lines stay in the database.
        var docs = await Db.Documents
            .AsNoTracking()
            .Where(d => d.FolderId == id)
            .OrderBy(d => d.OriginalFileName)
            .ToListAsync(ct);
        var details = docs.Select(d => DocumentPipelineMapper.ToDetailDto(d, LockTracker)).ToList();

        var fileName = $"{SafeFileName(folderName, "folder")}.{normalizedFormat}";
        return normalizedFormat == "csv"
            ? File(DocumentExporter.ToCsv(details), "text/csv; charset=utf-8", fileName)
            : File(
                DocumentExporter.ToXlsx(folderName, details),
                XlsxContentType,
                fileName);
    }
}
