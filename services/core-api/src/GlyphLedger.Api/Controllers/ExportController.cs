using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

[Route("api")]
public sealed class ExportController(GlyphLedgerDbContext db, IDocumentLockTracker lockTracker)
    : ApiControllerBase(db, lockTracker)
{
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
        if (normalizedFormat is not ("json" or "md" or "txt"))
        {
            return BadRequest(new { message = "Export format must be 'json', 'md', or 'txt'." });
        }

        var doc = await FullDocuments().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null)
        {
            return NotFound();
        }

        var detail = DocumentPipelineMapper.ToDetailDto(doc, LockTracker);
        var (content, contentType) = normalizedFormat switch
        {
            "txt" => (DocumentExporter.ToPlainText(detail), "text/plain; charset=utf-8"),
            "md" => (DocumentExporter.ToMarkdown(detail), "text/markdown; charset=utf-8"),
            _ => (JsonSerializer.Serialize(detail, ExportJsonOptions), "application/json")
        };
        var baseName = SafeFileName(Path.GetFileNameWithoutExtension(doc.OriginalFileName), "document");
        return File(Encoding.UTF8.GetBytes(content), contentType, $"{baseName}.{normalizedFormat}");
    }

    [HttpGet("folders/{id:guid}/export")]
    public async Task<IActionResult> ExportFolder(Guid id, [FromQuery] string format = "xlsx", CancellationToken ct = default)
    {
        var normalizedFormat = format.Trim().ToLowerInvariant();
        if (normalizedFormat is not ("csv" or "xlsx"))
        {
            return BadRequest(new { message = "Folder export format must be 'csv' or 'xlsx'." });
        }

        var folderName = await Db.Folders
            .AccessibleTo(CurrentUserId)
            .Where(f => f.Id == id)
            .Select(f => f.Name)
            .SingleOrDefaultAsync(ct);
        if (folderName is null)
        {
            return NotFound(new { message = "Folder not found." });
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
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
    }
}
