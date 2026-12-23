using System.Text.RegularExpressions;
using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

[Route("api/folders")]
public sealed partial class FoldersController(
    GlyphLedgerDbContext db,
    IFileStorageService fileStorage,
    IDocumentLockTracker lockTracker,
    ILogger<FoldersController> logger) : ApiControllerBase(db, lockTracker)
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<FolderDto>>> GetFolders(CancellationToken ct)
    {
        var userId = CurrentUserId;
        var folders = await Db.Folders
            .AsNoTracking()
            .AccessibleTo(userId)
            .OrderBy(f => f.Name)
            .ThenBy(f => f.CreatedAtUtc)
            .Select(f => new FolderDto(
                f.Id,
                f.Name,
                f.Slug,
                f.Documents.Count,
                f.CreatedByUser!.Username,
                f.CreatedAtUtc,
                f.CreatedByUserId == userId,
                f.Members
                    .OrderBy(m => m.User!.Username)
                    .Select(m => new FolderMemberDto(m.UserId, m.User!.Username))
                    .ToList()))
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

        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var normalizedName = name.ToLowerInvariant();
        var exists = await Db.Folders.AnyAsync(
            f => f.CreatedByUserId == user.Id && (f.Slug == slug || f.Name.ToLower() == normalizedName),
            ct);
        if (exists)
        {
            return Conflict(new { message = "You already have a folder with this name." });
        }

        var folder = new VirtualFolder
        {
            Id = Guid.NewGuid(),
            Name = name,
            Slug = slug,
            CreatedByUserId = user.Id,
            CreatedAtUtc = DateTime.UtcNow
        };

        Db.Folders.Add(folder);
        await Db.SaveChangesAsync(ct);

        var dto = new FolderDto(
            folder.Id,
            folder.Name,
            folder.Slug,
            0,
            user.Username,
            folder.CreatedAtUtc,
            IsOwner: true,
            Members: []);

        return Created($"/api/folders/{folder.Id}", dto);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteFolder(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId;
        var folder = await Db.Folders
            .AccessibleTo(userId)
            .Include(f => f.Documents)
            .ThenInclude(d => d.Pages)
            .SingleOrDefaultAsync(f => f.Id == id, ct);

        if (folder is null)
        {
            return NotFound();
        }

        if (folder.CreatedByUserId != userId)
        {
            return OwnerOnly();
        }

        var lockedDocument = folder.Documents.FirstOrDefault(d => !LockTracker.CanUserEdit(d.Id, userId));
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

        Db.Folders.Remove(folder);
        await Db.SaveChangesAsync(ct);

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

    /// <summary>Lets another account read and edit everything in the folder.</summary>
    [HttpPost("{id:guid}/members")]
    [EnableRateLimiting(RateLimitPolicies.Sharing)]
    public async Task<ActionResult<FolderMemberDto>> AddMember(
        Guid id,
        [FromBody] AddFolderMemberRequest request,
        CancellationToken ct)
    {
        var userId = CurrentUserId;
        var folder = await Db.Folders.AccessibleTo(userId).Include(f => f.Members).SingleOrDefaultAsync(f => f.Id == id, ct);
        if (folder is null)
        {
            return NotFound();
        }

        if (folder.CreatedByUserId != userId)
        {
            return OwnerOnly();
        }

        var identifier = (request.UsernameOrEmail ?? string.Empty).Trim().ToLowerInvariant();
        var member = await Db.Users.SingleOrDefaultAsync(
            u => u.Username.ToLower() == identifier || u.Email.ToLower() == identifier, ct);
        if (member is null)
        {
            return NotFound(new { message = "No account has that username or email." });
        }

        if (member.Id == userId || folder.Members.Any(m => m.UserId == member.Id))
        {
            return Conflict(new { message = $"{member.Username} already has access to this folder." });
        }

        Db.FolderMembers.Add(new FolderMember { FolderId = id, UserId = member.Id });
        await Db.SaveChangesAsync(ct);
        return Ok(new FolderMemberDto(member.Id, member.Username));
    }

    /// <summary>The owner can remove anyone; everyone else can only leave.</summary>
    [HttpDelete("{id:guid}/members/{memberId:guid}")]
    public async Task<IActionResult> RemoveMember(Guid id, Guid memberId, CancellationToken ct)
    {
        var userId = CurrentUserId;
        var folder = await Db.Folders.AccessibleTo(userId).Include(f => f.Members).SingleOrDefaultAsync(f => f.Id == id, ct);
        var member = folder?.Members.SingleOrDefault(m => m.UserId == memberId);
        if (folder is null || member is null)
        {
            return NotFound();
        }

        if (folder.CreatedByUserId != userId && memberId != userId)
        {
            return OwnerOnly();
        }

        Db.FolderMembers.Remove(member);
        await Db.SaveChangesAsync(ct);
        return NoContent();
    }

    private ObjectResult OwnerOnly() =>
        StatusCode(StatusCodes.Status403Forbidden, new { message = "Only the folder's owner can do that." });

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugNonAlphanumericRegex();
}
