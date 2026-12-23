using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlyphLedger.Api.Hubs;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/documents")]
public sealed class DocumentsController(
    GlyphLedgerDbContext db,
    IFileStorageService fileStorage,
    IAiEngineClient aiClient,
    IDocumentLockTracker lockTracker,
    IHubContext<DocumentLockHub> hubContext,
    ILogger<DocumentsController> logger) : ControllerBase
{
    private const int MaxLanguageHintLength = 32;
    private const int MaxFileNameLength = 260;

    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [HttpGet("/api/folders/{folderId:guid}/documents")]
    public async Task<ActionResult<IReadOnlyList<DocumentSummaryDto>>> GetFolderDocuments(
        Guid folderId,
        CancellationToken ct)
    {
        var folderExists = await db.Folders.AnyAsync(f => f.Id == folderId, ct);
        if (!folderExists)
        {
            return NotFound(new { message = "Folder not found." });
        }

        var docs = await db.Documents
            .AsNoTracking()
            .Include(d => d.UploadedByUser)
            .Where(d => d.FolderId == folderId)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToListAsync(ct);

        var summaries = docs
            .Select(d => DocumentPipelineMapper.ToSummaryDto(d, lockTracker))
            .ToList();

        return Ok(summaries);
    }

    [HttpPost]
    public async Task<ActionResult<IReadOnlyList<DocumentDetailDto>>> UploadDocuments(
        [FromForm] Guid folderId,
        [FromForm] string? languageHint,
        [FromForm] List<IFormFile> files,
        CancellationToken ct)
    {
        var folder = await db.Folders.SingleOrDefaultAsync(f => f.Id == folderId, ct);
        if (folder is null)
        {
            return NotFound(new { message = "Folder not found." });
        }

        if (files is null || files.Count == 0)
        {
            return BadRequest(new { message = "At least one file is required." });
        }

        var effectiveHint = string.IsNullOrWhiteSpace(languageHint) ? "auto" : languageHint.Trim();
        if (effectiveHint.Length > MaxLanguageHintLength)
        {
            return BadRequest(new { message = "Language hint is too long." });
        }

        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var validatedFiles = new List<(IFormFile File, string MimeType)>(files.Count);
        foreach (var file in files)
        {
            await using var stream = file.OpenReadStream();
            var (isValid, error, detectedMimeType) = fileStorage.ValidateUpload(
                file.FileName,
                file.ContentType,
                file.Length,
                stream);

            if (!isValid)
            {
                return BadRequest(new { message = error ?? $"Invalid upload '{file.FileName}'." });
            }

            validatedFiles.Add((file, detectedMimeType));
        }

        // The batch is all-or-nothing: rows are committed once, after every file was analyzed.
        var createdDocs = new List<Document>(validatedFiles.Count);
        var savedFiles = new Dictionary<Guid, List<string>>();
        var currentFileName = string.Empty;

        try
        {
            foreach (var (file, detectedMimeType) in validatedFiles)
            {
                currentFileName = Path.GetFileName(file.FileName);
                var docId = Guid.NewGuid();
                var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
                var savedPaths = new List<string>();
                savedFiles[docId] = savedPaths;

                await using var uploadStream = file.OpenReadStream();
                var storedOriginalPath = await fileStorage.SaveOriginalAsync(docId, ext, uploadStream, ct);
                savedPaths.Add(storedOriginalPath);

                if (uploadStream.CanSeek)
                {
                    uploadStream.Position = 0;
                }

                AiAnalyzeResult aiResult;
                if (uploadStream.CanSeek)
                {
                    aiResult = await aiClient.AnalyzeDocumentAsync(uploadStream, file.FileName, effectiveHint, ct);
                }
                else
                {
                    await using var storedStream = await fileStorage.OpenReadAsync(storedOriginalPath, ct)
                        ?? throw new InvalidOperationException("Saved document could not be reopened for analysis.");
                    aiResult = await aiClient.AnalyzeDocumentAsync(storedStream, file.FileName, effectiveHint, ct);
                }

                var now = DateTime.UtcNow;
                var doc = new Document
                {
                    Id = docId,
                    FolderId = folder.Id,
                    Folder = folder,
                    OriginalFileName = TruncateFileName(currentFileName),
                    StoredFilePath = storedOriginalPath,
                    MimeType = detectedMimeType,
                    FileSizeBytes = file.Length,
                    LanguageHint = effectiveHint,
                    UploadedByUserId = user.Id,
                    UploadedByUser = user,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };

                var (pages, lines) = await DocumentPipelineMapper.BuildPagesAndApplyAnalysisAsync(
                    doc, aiResult, storedOriginalPath, fileStorage, ct);
                savedPaths.AddRange(pages.Select(p => p.ImageStoredPath));
                doc.Pages = pages;
                doc.Lines = lines;

                createdDocs.Add(doc);
            }

            db.Documents.AddRange(createdDocs);
            await db.SaveChangesAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            await CleanupBatchAsync(savedFiles);
            return AiEngineFailure(ex, currentFileName, "AI engine failed while analyzing document.");
        }
        catch
        {
            await CleanupBatchAsync(savedFiles);
            throw;
        }

        var createdDtos = createdDocs
            .Select(d => DocumentPipelineMapper.ToDetailDto(d, lockTracker))
            .ToList();
        return Created($"/api/folders/{folder.Id}/documents", createdDtos);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DocumentDetailDto>> GetDocument(Guid id, CancellationToken ct)
    {
        var doc = await LoadFullDocumentAsync(id, asNoTracking: true, ct);
        if (doc is null)
        {
            return NotFound();
        }

        return Ok(DocumentPipelineMapper.ToDetailDto(doc, lockTracker));
    }

    [HttpGet("{id:guid}/pages/{pageNumber:int}/image")]
    public async Task<IActionResult> GetPageImage(Guid id, int pageNumber, CancellationToken ct)
    {
        var page = await db.DocumentPages
            .AsNoTracking()
            .Include(p => p.Document)
            .SingleOrDefaultAsync(p => p.DocumentId == id && p.PageNumber == pageNumber, ct);

        if (page is null)
        {
            return NotFound();
        }

        var stream = await fileStorage.OpenReadAsync(page.ImageStoredPath, ct);
        if (stream is null)
        {
            return NotFound();
        }

        var contentType = Path.GetExtension(page.ImageStoredPath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".tif" or ".tiff" => "image/tiff",
            ".pdf" => "application/pdf",
            _ => page.Document?.MimeType ?? "application/octet-stream"
        };

        return File(stream, contentType);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteDocument(Guid id, CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await db.Documents
            .Include(d => d.Pages)
            .SingleOrDefaultAsync(d => d.Id == id, ct);

        if (doc is null)
        {
            return NotFound();
        }

        if (!lockTracker.CanUserEdit(id, user.Id))
        {
            return Conflict(new
            {
                message = "Document is currently locked by another user.",
                lockState = lockTracker.GetLockState(id)
            });
        }

        var pathsToDelete = new List<string> { doc.StoredFilePath }
            .Concat(doc.Pages.Select(p => p.ImageStoredPath))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        db.Documents.Remove(doc);
        await db.SaveChangesAsync(ct);

        lockTracker.ReleaseLock(id, user.Id);

        await CleanupFilesBestEffortAsync(id, pathsToDelete);

        return NoContent();
    }

    [HttpPost("{id:guid}/reanalyze")]
    public async Task<ActionResult<DocumentDetailDto>> ReanalyzeDocument(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReanalyzeDocumentRequest? request,
        CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await LoadFullDocumentAsync(id, asNoTracking: false, ct);
        if (doc is null)
        {
            return NotFound();
        }

        if (!lockTracker.CanUserEdit(id, user.Id))
        {
            return Conflict(new
            {
                message = "Document is currently locked by another user.",
                lockState = lockTracker.GetLockState(id)
            });
        }

        await using var originalStream = await fileStorage.OpenReadAsync(doc.StoredFilePath, ct);
        if (originalStream is null)
        {
            return NotFound(new { message = "Original document file could not be found in storage." });
        }

        var effectiveHint = !string.IsNullOrWhiteSpace(request?.LanguageHint)
            ? request.LanguageHint.Trim()
            : doc.LanguageHint;
        if (effectiveHint.Length > MaxLanguageHintLength)
        {
            return BadRequest(new { message = "Language hint is too long." });
        }

        AiAnalyzeResult aiResult;
        try
        {
            aiResult = await aiClient.AnalyzeDocumentAsync(originalStream, doc.OriginalFileName, effectiveHint, ct);
        }
        catch (HttpRequestException ex)
        {
            return AiEngineFailure(ex, doc.OriginalFileName, "AI engine failed while reanalyzing document.");
        }

        doc.LanguageHint = effectiveHint;
        doc.UpdatedAtUtc = DateTime.UtcNow;

        var (newPages, newLines) = await DocumentPipelineMapper.BuildPagesAndApplyAnalysisAsync(
            doc, aiResult, doc.StoredFilePath, fileStorage, ct);

        // Replace pages and lines in one transaction so a failure never leaves the document empty.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.OcrLines.RemoveRange(doc.Lines);
        db.DocumentPages.RemoveRange(doc.Pages);
        await db.SaveChangesAsync(ct);

        db.DocumentPages.AddRange(newPages);
        db.OcrLines.AddRange(newLines);
        doc.Pages = newPages;
        doc.Lines = newLines;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var detailDto = DocumentPipelineMapper.ToDetailDto(doc, lockTracker);
        await hubContext.Clients.Group(DocumentLockHub.GroupName(id))
            .SendAsync("DocumentUpdated", detailDto, ct);

        return Ok(detailDto);
    }

    [HttpPut("{id:guid}/lines")]
    public async Task<ActionResult<DocumentDetailDto>> UpdateLines(
        Guid id,
        [FromBody] UpdateDocumentLinesRequest request,
        CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await LoadFullDocumentAsync(id, asNoTracking: false, ct);
        if (doc is null)
        {
            return NotFound();
        }

        if (!lockTracker.CanUserEdit(id, user.Id))
        {
            return Conflict(new
            {
                message = "Document is currently locked by another user.",
                lockState = lockTracker.GetLockState(id)
            });
        }

        if (request.Lines is null)
        {
            return BadRequest(new { message = "Lines payload is required." });
        }

        var lineLookup = doc.Lines.ToDictionary(l => l.Id);
        foreach (var item in request.Lines)
        {
            if (lineLookup.TryGetValue(item.Id, out var existingLine))
            {
                existingLine.Text = item.Text ?? string.Empty;
            }
        }

        var orderedLines = doc.Lines
            .OrderBy(l => l.PageNumber)
            .ThenBy(l => l.LineIndex)
            .Select(l => l.Text)
            .ToList();
        var fullText = string.Join("\n", orderedLines);

        try
        {
            var classifyResult = await aiClient.ClassifyTextAsync(fullText, orderedLines, doc.HasFace, ct);
            DocumentPipelineMapper.ApplyClassificationResult(doc, classifyResult);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "AI engine communication failed while re-classifying document {DocumentId}.", id);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "AI engine failed while classifying updated text."
            });
        }

        await db.SaveChangesAsync(ct);

        var detailDto = DocumentPipelineMapper.ToDetailDto(doc, lockTracker);
        await hubContext.Clients.Group(DocumentLockHub.GroupName(id))
            .SendAsync("DocumentUpdated", detailDto, ct);

        return Ok(detailDto);
    }

    [HttpPost("{id:guid}/confirm-type")]
    public async Task<ActionResult<ConfirmTypeResponse>> ConfirmType(
        Guid id,
        [FromBody] ConfirmDocumentTypeRequest request,
        CancellationToken ct)
    {
        if (!Enum.IsDefined(request.ConfirmedType) || request.ConfirmedType == DocumentCategory.Unknown)
        {
            return BadRequest(new { message = "ConfirmedType must be IdCard, Document, or Form." });
        }

        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await LoadFullDocumentAsync(id, asNoTracking: false, ct);
        if (doc is null)
        {
            return NotFound();
        }

        if (!lockTracker.CanUserEdit(id, user.Id))
        {
            return Conflict(new
            {
                message = "Document is currently locked by another user.",
                lockState = lockTracker.GetLockState(id)
            });
        }

        var orderedLines = doc.Lines
            .OrderBy(l => l.PageNumber)
            .ThenBy(l => l.LineIndex)
            .Select(l => l.Text);
        var fullText = string.Join("\n", orderedLines);

        ActiveLearningResultDto activeLearningResult;
        try
        {
            activeLearningResult = await aiClient.AddActiveLearningSampleAsync(
                fullText,
                request.ConfirmedType,
                doc.HasFace,
                autoRetrain: true,
                ct);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "AI engine communication failed while submitting active learning sample for {DocumentId}.", id);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "AI engine failed while recording active learning sample."
            });
        }

        doc.ConfirmedType = request.ConfirmedType;
        doc.IsConfirmed = true;
        if (activeLearningResult.Retrained && !string.IsNullOrWhiteSpace(activeLearningResult.ModelVersion))
        {
            doc.ModelVersion = activeLearningResult.ModelVersion;
        }
        doc.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        var detailDto = DocumentPipelineMapper.ToDetailDto(doc, lockTracker);
        await hubContext.Clients.Group(DocumentLockHub.GroupName(id))
            .SendAsync("DocumentUpdated", detailDto, ct);

        return Ok(new ConfirmTypeResponse(detailDto, activeLearningResult));
    }

    [HttpPost("{id:guid}/lock")]
    public async Task<ActionResult<LockStateDto>> AcquireLock(Guid id, CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await db.Documents.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null)
        {
            return NotFound();
        }

        var (acquired, state) = lockTracker.TryAcquireLock(id, user.Id, user.Username, $"rest:{user.Id}");
        if (!acquired)
        {
            return Conflict(state);
        }

        doc.LockedByUserId = user.Id;
        doc.LockAcquiredAtUtc = state.AcquiredAtUtc;
        await db.SaveChangesAsync(ct);

        await hubContext.Clients.Group(DocumentLockHub.GroupName(id))
            .SendAsync("LockUpdated", state, ct);

        return Ok(state);
    }

    [HttpPost("{id:guid}/unlock")]
    public async Task<ActionResult<LockStateDto>> ReleaseLock(Guid id, CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await db.Documents.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null)
        {
            return NotFound();
        }

        var current = lockTracker.GetLockState(id);
        if (current.IsLocked && current.LockedByUserId != user.Id)
        {
            return Conflict(current);
        }

        var state = lockTracker.ReleaseLock(id, user.Id);
        if (!state.IsLocked)
        {
            doc.LockedByUserId = null;
            doc.LockAcquiredAtUtc = null;
            await db.SaveChangesAsync(ct);
        }

        await hubContext.Clients.Group(DocumentLockHub.GroupName(id))
            .SendAsync("LockUpdated", state, ct);

        return Ok(state);
    }

    [HttpGet("{id:guid}/export")]
    public async Task<IActionResult> ExportDocument(
        Guid id,
        [FromQuery] string format = "json",
        CancellationToken ct = default)
    {
        var normalizedFormat = (format ?? "json").Trim().ToLowerInvariant();
        if (normalizedFormat is not ("json" or "md" or "txt"))
        {
            return BadRequest(new { message = "Export format must be 'json', 'md', or 'txt'." });
        }

        var doc = await LoadFullDocumentAsync(id, asNoTracking: true, ct);
        if (doc is null)
        {
            return NotFound();
        }

        var baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(doc.OriginalFileName));
        var detail = DocumentPipelineMapper.ToDetailDto(doc, lockTracker);

        return normalizedFormat switch
        {
            "json" => File(
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(detail, ExportJsonOptions)),
                "application/json",
                $"{baseName}.json"),
            "txt" => File(
                Encoding.UTF8.GetBytes(BuildPlainTextExport(detail)),
                "text/plain; charset=utf-8",
                $"{baseName}.txt"),
            "md" => File(
                Encoding.UTF8.GetBytes(BuildMarkdownExport(detail)),
                "text/markdown; charset=utf-8",
                $"{baseName}.md"),
            _ => BadRequest()
        };
    }

    private async Task<Document?> LoadFullDocumentAsync(Guid id, bool asNoTracking, CancellationToken ct)
    {
        IQueryable<Document> query = db.Documents
            .Include(d => d.Folder)
            .Include(d => d.UploadedByUser)
            .Include(d => d.Pages)
            .Include(d => d.Lines);

        if (asNoTracking)
        {
            query = query.AsNoTracking();
        }

        return await query.SingleOrDefaultAsync(d => d.Id == id, ct);
    }

    private async Task<User?> GetCurrentUserAsync(CancellationToken ct)
    {
        var rawUserId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (!Guid.TryParse(rawUserId, out var userId))
        {
            return null;
        }

        return await db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);
    }

    /// <summary>Maps an unreadable file to 400 and any other AI engine failure to 502.</summary>
    private ObjectResult AiEngineFailure(HttpRequestException ex, string fileName, string fallbackMessage)
    {
        if (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            logger.LogWarning(ex, "AI engine rejected {FileName} as unreadable.", fileName);
            return BadRequest(new
            {
                message = $"'{fileName}' could not be read. The file may be corrupt or password-protected."
            });
        }

        logger.LogError(ex, "AI engine communication failed while analyzing {FileName}.", fileName);
        return StatusCode(StatusCodes.Status502BadGateway, new { message = fallbackMessage });
    }

    private static string TruncateFileName(string fileName)
    {
        if (fileName.Length <= MaxFileNameLength)
        {
            return fileName;
        }

        var ext = Path.GetExtension(fileName);
        return fileName[..(MaxFileNameLength - ext.Length)] + ext;
    }

    private async Task CleanupBatchAsync(Dictionary<Guid, List<string>> savedFiles)
    {
        foreach (var (documentId, paths) in savedFiles)
        {
            await CleanupFilesBestEffortAsync(documentId, paths);
        }
    }

    private async Task CleanupFilesBestEffortAsync(Guid documentId, IEnumerable<string> paths)
    {
        try
        {
            await fileStorage.DeleteDocumentFilesAsync(documentId, paths, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Best-effort physical file cleanup failed for document {DocumentId}.", documentId);
        }
    }

    private static string BuildPlainTextExport(DocumentDetailDto detail)
    {
        var lines = detail.Pages
            .OrderBy(p => p.PageNumber)
            .SelectMany(p => p.Lines.OrderBy(l => l.LineIndex).Select(l => l.Text));
        return string.Join(Environment.NewLine, lines);
    }

    private static string BuildMarkdownExport(DocumentDetailDto detail)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {detail.OriginalFileName}");
        sb.AppendLine();
        sb.AppendLine("## Metadata");
        sb.AppendLine($"- **Folder:** {detail.FolderName}");
        sb.AppendLine($"- **Predicted Type:** {detail.PredictedType} ({detail.Confidence:P1})");
        sb.AppendLine($"- **Confirmed Type:** {(detail.IsConfirmed && detail.ConfirmedType.HasValue ? detail.ConfirmedType.Value.ToString() : "Unconfirmed")}");
        sb.AppendLine($"- **Has Face:** {(detail.HasFace ? $"Yes ({detail.FaceCount})" : "No")}");
        sb.AppendLine($"- **Pages:** {detail.PageCount}");
        sb.AppendLine($"- **Language Hint:** {detail.LanguageHint}");
        sb.AppendLine($"- **Model Version:** {detail.ModelVersion}");
        sb.AppendLine();

        if (detail.ExtractedFields.ValueKind == JsonValueKind.Object)
        {
            var props = detail.ExtractedFields.EnumerateObject().ToList();
            if (props.Count > 0)
            {
                sb.AppendLine("## Extracted Fields");
                foreach (var prop in props)
                {
                    sb.AppendLine($"- **{prop.Name}:** {prop.Value}");
                }

                sb.AppendLine();
            }
        }

        sb.AppendLine("## OCR Text");
        foreach (var page in detail.Pages.OrderBy(p => p.PageNumber))
        {
            sb.AppendLine();
            sb.AppendLine($"### Page {page.PageNumber}");
            foreach (var line in page.Lines.OrderBy(l => l.LineIndex))
            {
                sb.AppendLine(line.Text);
            }
        }

        return sb.ToString();
    }

    private static string SanitizeFileName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return "document";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(rawName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "document" : cleaned;
    }
}
