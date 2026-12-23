using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

/// <summary>Uploading, listing, viewing and deleting documents. Reading them happens in the background.</summary>
[Route("api/documents")]
public sealed class DocumentsController(
    GlyphLedgerDbContext db,
    IFileStorageService fileStorage,
    IDocumentLockTracker lockTracker,
    DocumentProcessingQueue processingQueue,
    ILogger<DocumentsController> logger) : ApiControllerBase(db, lockTracker)
{
    private const int MaxLanguageHintLength = 32;
    private const int MaxFileNameLength = 260;

    [HttpGet("/api/folders/{folderId:guid}/documents")]
    public async Task<ActionResult<IReadOnlyList<DocumentSummaryDto>>> GetFolderDocuments(
        Guid folderId,
        CancellationToken ct)
    {
        if (!await Db.Folders.AccessibleTo(CurrentUserId).AnyAsync(f => f.Id == folderId, ct))
        {
            return NotFound(new { message = "Folder not found." });
        }

        var docs = await Db.Documents
            .AsNoTracking()
            .Include(d => d.UploadedByUser)
            .Where(d => d.FolderId == folderId)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToListAsync(ct);

        var linesToReview = await Db.OcrLines
            .Where(l => l.Document!.FolderId == folderId)
            .AwaitingReview()
            .GroupBy(l => l.DocumentId)
            .Select(g => new { DocumentId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.DocumentId, g => g.Count, ct);

        return Ok(docs
            .Select(d => DocumentPipelineMapper.ToSummaryDto(d, LockTracker, linesToReview.GetValueOrDefault(d.Id)))
            .ToList());
    }

    /// <summary>
    /// Stores the files and returns at once; each document is Pending until the background worker has read it.
    /// A file the user can already open somewhere is refused with its location, unless allowDuplicate is set.
    /// </summary>
    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.Upload)]
    public async Task<ActionResult<IReadOnlyList<DocumentDetailDto>>> UploadDocuments(
        [FromForm] Guid folderId,
        [FromForm] string? languageHint,
        [FromForm] List<IFormFile> files,
        [FromForm] bool allowDuplicate = false,
        CancellationToken ct = default)
    {
        var folder = await Db.Folders.AccessibleTo(CurrentUserId).SingleOrDefaultAsync(f => f.Id == folderId, ct);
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

        var validatedFiles = new List<(IFormFile File, string MimeType, string ContentHash)>(files.Count);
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

            stream.Position = 0;
            var contentHash = await ContentHasher.HashAsync(stream, ct);
            if (!allowDuplicate && await FindDuplicateAsync(contentHash, ct) is { } duplicate)
            {
                return Conflict(new
                {
                    message = $"'{file.FileName}' is already in the folder '{duplicate.FolderName}'"
                        + (duplicate.FileName == file.FileName ? "." : $" as '{duplicate.FileName}'."),
                    duplicate
                });
            }

            validatedFiles.Add((file, detectedMimeType, contentHash));
        }

        var createdDocs = new List<Document>(validatedFiles.Count);
        try
        {
            foreach (var (file, detectedMimeType, contentHash) in validatedFiles)
            {
                var docId = Guid.NewGuid();
                await using var uploadStream = file.OpenReadStream();
                var storedPath = await fileStorage.SaveOriginalAsync(
                    docId, Path.GetExtension(file.FileName).ToLowerInvariant(), uploadStream, ct);

                var now = DateTime.UtcNow;
                createdDocs.Add(new Document
                {
                    Id = docId,
                    FolderId = folder.Id,
                    Folder = folder,
                    OriginalFileName = TruncateFileName(Path.GetFileName(file.FileName)),
                    StoredFilePath = storedPath,
                    MimeType = detectedMimeType,
                    FileSizeBytes = file.Length,
                    ContentHash = contentHash,
                    LanguageHint = effectiveHint,
                    Status = DocumentStatus.Pending,
                    UploadedByUserId = user.Id,
                    UploadedByUser = user,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
            }

            Db.Documents.AddRange(createdDocs);
            await Db.SaveChangesAsync(ct);
        }
        catch
        {
            foreach (var doc in createdDocs)
            {
                await CleanupFilesBestEffortAsync(doc.Id, [doc.StoredFilePath]);
            }

            throw;
        }

        foreach (var doc in createdDocs)
        {
            processingQueue.Enqueue(doc.Id);
        }

        return Created(
            $"/api/folders/{folder.Id}/documents",
            createdDocs.Select(d => DocumentPipelineMapper.ToDetailDto(d, LockTracker)).ToList());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DocumentDetailDto>> GetDocument(Guid id, CancellationToken ct)
    {
        var doc = await FullDocuments().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct);
        return doc is null ? NotFound() : Ok(DocumentPipelineMapper.ToDetailDto(doc, LockTracker));
    }

    [HttpGet("{id:guid}/pages/{pageNumber:int}/image")]
    public async Task<IActionResult> GetPageImage(Guid id, int pageNumber, CancellationToken ct)
    {
        var page = await Db.Documents
            .AccessibleTo(CurrentUserId)
            .Where(d => d.Id == id)
            .SelectMany(d => d.Pages)
            .AsNoTracking()
            .Include(p => p.Document)
            .SingleOrDefaultAsync(p => p.PageNumber == pageNumber, ct);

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

        var doc = await Db.Documents
            .AccessibleTo(user.Id)
            .Include(d => d.Pages)
            .SingleOrDefaultAsync(d => d.Id == id, ct);

        if (doc is null)
        {
            return NotFound();
        }

        if (!LockTracker.CanUserEdit(id, user.Id))
        {
            return LockedByOther(id);
        }

        var pathsToDelete = new List<string> { doc.StoredFilePath }
            .Concat(doc.Pages.Select(p => p.ImageStoredPath))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Db.Documents.Remove(doc);
        await Db.SaveChangesAsync(ct);

        LockTracker.ReleaseLock(id, user.Id);

        await CleanupFilesBestEffortAsync(id, pathsToDelete);

        return NoContent();
    }

    /// <summary>Queues the document to be read again. Its current text stays until the new reading is ready.</summary>
    [HttpPost("{id:guid}/reanalyze")]
    [EnableRateLimiting(RateLimitPolicies.Upload)]
    public async Task<ActionResult<DocumentDetailDto>> ReanalyzeDocument(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReanalyzeDocumentRequest? request,
        CancellationToken ct)
    {
        var (doc, problem) = await LoadForEditingAsync(id, ct);
        if (doc is null)
        {
            return problem!;
        }

        var hint = string.IsNullOrWhiteSpace(request?.LanguageHint) ? doc.LanguageHint : request.LanguageHint.Trim();
        if (hint.Length > MaxLanguageHintLength)
        {
            return BadRequest(new { message = "Language hint is too long." });
        }

        doc.LanguageHint = hint;
        doc.Status = DocumentStatus.Pending;
        doc.ErrorMessage = null;
        await Db.SaveChangesAsync(ct);
        processingQueue.Enqueue(id);

        return Accepted(DocumentPipelineMapper.ToDetailDto(doc, LockTracker));
    }

    private Task<DuplicateDocumentDto?> FindDuplicateAsync(string contentHash, CancellationToken ct) => Db.Documents
        .AccessibleTo(CurrentUserId)
        .Where(d => d.ContentHash == contentHash)
        .OrderBy(d => d.CreatedAtUtc)
        .Select(d => new DuplicateDocumentDto(d.Id, d.OriginalFileName, d.FolderId, d.Folder!.Name))
        .FirstOrDefaultAsync(ct);

    private static string TruncateFileName(string fileName)
    {
        if (fileName.Length <= MaxFileNameLength)
        {
            return fileName;
        }

        var ext = Path.GetExtension(fileName);
        return fileName[..(MaxFileNameLength - ext.Length)] + ext;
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
}
