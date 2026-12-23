using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.RegularExpressions;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/folders")]
public partial class FoldersController(
    GlyphLedgerDbContext db,
    IFileStorageService fileStorage,
    IDocumentLockTracker lockTracker,
    ILogger<FoldersController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<FolderDto>>> GetFolders(CancellationToken ct)
    {
        var folders = await db.Folders
            .AsNoTracking()
            .OrderBy(f => f.Name)
            .ThenBy(f => f.CreatedAtUtc)
            .Select(f => new FolderDto(
                f.Id,
                f.Name,
                f.Slug,
                f.Documents.Count,
                f.CreatedByUser != null ? f.CreatedByUser.Username : string.Empty,
                f.CreatedAtUtc))
            .ToListAsync(ct);

        return Ok(folders);
    }

    [HttpPost]
    public async Task<ActionResult<FolderDto>> CreateFolder(
        [FromBody] CreateFolderRequest request,
        CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) ||
            name.Length > 80 ||
            name.Contains("..", StringComparison.Ordinal) ||
            name.Contains('/') ||
            name.Contains('\\'))
        {
            return BadRequest(new { message = "Folder name must be 1-80 characters and cannot contain '..', '/', or '\\'." });
        }

        var slug = SlugNonAlphanumericRegex().Replace(name.ToLowerInvariant(), "-").Trim('-');
        if (string.IsNullOrWhiteSpace(slug))
        {
            return BadRequest(new { message = "Folder name must contain at least one alphanumeric character." });
        }

        var normalizedName = name.ToLowerInvariant();
        var exists = await db.Folders.AnyAsync(
            f => f.Slug == slug || f.Name.ToLower() == normalizedName,
            ct);

        if (exists)
        {
            return Conflict(new { message = "A folder with this name or slug already exists." });
        }

        var rawUserId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (!Guid.TryParse(rawUserId, out var userId))
        {
            return Unauthorized();
        }

        var user = await db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, ct);

        if (user is null)
        {
            return Unauthorized();
        }

        var folder = new VirtualFolder
        {
            Id = Guid.NewGuid(),
            Name = name,
            Slug = slug,
            CreatedByUserId = user.Id,
            CreatedAtUtc = DateTime.UtcNow
        };

        db.Folders.Add(folder);
        await db.SaveChangesAsync(ct);

        var dto = new FolderDto(
            folder.Id,
            folder.Name,
            folder.Slug,
            0,
            user.Username,
            folder.CreatedAtUtc);

        return Created($"/api/folders/{folder.Id}", dto);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteFolder(Guid id, CancellationToken ct)
    {
        var folder = await db.Folders
            .Include(f => f.Documents)
            .ThenInclude(d => d.Pages)
            .SingleOrDefaultAsync(f => f.Id == id, ct);

        if (folder is null)
        {
            return NotFound();
        }

        var rawUserId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (!Guid.TryParse(rawUserId, out var userId))
        {
            return Unauthorized();
        }

        var lockedDocument = folder.Documents.FirstOrDefault(d => !lockTracker.CanUserEdit(d.Id, userId));
        if (lockedDocument is not null)
        {
            return Conflict(new
            {
                message = $"'{lockedDocument.OriginalFileName}' in this folder is currently locked by another user."
            });
        }

        var filesToDelete = folder.Documents
            .Select(doc => (
                DocumentId: doc.Id,
                Paths: new List<string> { doc.StoredFilePath }
                    .Concat(doc.Pages.Select(p => p.ImageStoredPath))
                    .ToList()))
            .ToList();

        db.Folders.Remove(folder);
        await db.SaveChangesAsync(ct);

        if (filesToDelete.Count > 0)
        {
            foreach (var item in filesToDelete)
            {
                try
                {
                    await fileStorage.DeleteDocumentFilesAsync(item.DocumentId, item.Paths, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "Best-effort physical file cleanup failed for document {DocumentId} after folder {FolderId} deletion.",
                        item.DocumentId,
                        id);
                }
            }
        }

        return NoContent();
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugNonAlphanumericRegex();
}
