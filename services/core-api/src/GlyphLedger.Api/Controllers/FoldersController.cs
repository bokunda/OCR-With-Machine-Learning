using System.Text.RegularExpressions;
using GlyphLedger.Api.Auth;
using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Storage;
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
    private const int MaxCustomFields = 20;

    [HttpGet]
    [AllowApiKey]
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
                    .ToList(),
                Array.Empty<CustomFieldDto>()))
            .ToListAsync(ct);
        var fields = (await Db.CustomFields
            .AsNoTracking()
            .Where(field => Db.Folders.AccessibleTo(userId).Any(f => f.Id == field.FolderId))
            .OrderBy(field => field.CreatedAtUtc)
            .ToListAsync(ct)).ToLookup(field => field.FolderId, ToDto);

        return Ok(folders.Select(f => f with { CustomFields = fields[f.Id].ToList() }).ToList());
    }

    [HttpPost]
    [AllowApiKey]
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
            return BadRequest(ApiErrors.FolderNameInvalid);
        }

        var slug = SlugNonAlphanumericRegex().Replace(SearchNormalizer.Normalize(name), "-").Trim('-');
        if (string.IsNullOrWhiteSpace(slug))
        {
            return BadRequest(ApiErrors.FolderNameNeedsLetter);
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
            return Conflict(ApiErrors.FolderExists);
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
            Members: [],
            CustomFields: []);

        return Created($"/api/folders/{folder.Id}", dto);
    }

    [HttpDelete("{id:guid}")]
    [AllowApiKey]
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
            return Conflict(ApiErrors.FolderInUse(lockedDocument.OriginalFileName));
        }

        var documents = folder.Documents.ToList();
        Db.Folders.Remove(folder);
        await Db.SaveChangesAsync(ct);

        await fileStorage.DeleteBestEffortAsync(documents, logger);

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
            return NotFound(ApiErrors.MemberNotFound);
        }

        if (member.Id == userId || folder.Members.Any(m => m.UserId == member.Id))
        {
            return Conflict(ApiErrors.MemberExists(member.Username));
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

    /// <summary>Adds a value to look for in every document of the folder, also in those already read.</summary>
    [HttpPost("{id:guid}/fields")]
    public Task<ActionResult<CustomFieldDto>> AddField(Guid id, [FromBody] SaveCustomFieldRequest request, CancellationToken ct) =>
        SaveFieldAsync(id, null, request, ct);

    [HttpPut("{id:guid}/fields/{fieldId:guid}")]
    public Task<ActionResult<CustomFieldDto>> UpdateField(
        Guid id, Guid fieldId, [FromBody] SaveCustomFieldRequest request, CancellationToken ct) =>
        SaveFieldAsync(id, fieldId, request, ct);

    [HttpDelete("{id:guid}/fields/{fieldId:guid}")]
    public async Task<IActionResult> DeleteField(Guid id, Guid fieldId, CancellationToken ct)
    {
        var (folder, problem) = await LoadOwnFolderWithFieldsAsync(id, ct);
        if (folder is null)
        {
            return problem!;
        }

        var field = folder.CustomFields.SingleOrDefault(f => f.Id == fieldId);
        if (field is null)
        {
            return NotFound(ApiErrors.CustomFieldNotFound);
        }

        Db.CustomFields.Remove(field);
        await Db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task<ActionResult<CustomFieldDto>> SaveFieldAsync(
        Guid id, Guid? fieldId, SaveCustomFieldRequest request, CancellationToken ct)
    {
        var (folder, problem) = await LoadOwnFolderWithFieldsAsync(id, ct);
        if (folder is null)
        {
            return problem!;
        }

        var name = request.Name?.Trim() ?? string.Empty;
        var labels = (request.Labels ?? [])
            .Select(l => string.Join(' ', (l ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(l => l.Length > 0)
            .Distinct()
            .ToList();
        if (labels.Count == 0)
        {
            labels.Add(string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        }

        if (name.Length is 0 or > 60 || !Enum.IsDefined(request.Type) || labels.Count > 10 ||
            labels.Any(l => l.Length > 80 || !CustomFieldReader.FoldLabel(l).Any(char.IsLetterOrDigit)))
        {
            return BadRequest(ApiErrors.CustomFieldInvalid);
        }

        if (folder.CustomFields.Any(f => f.Id != fieldId && SearchNormalizer.Normalize(f.Name) == SearchNormalizer.Normalize(name)))
        {
            return Conflict(ApiErrors.CustomFieldExists);
        }

        var field = folder.CustomFields.SingleOrDefault(f => f.Id == fieldId);
        if (fieldId is not null && field is null)
        {
            return NotFound(ApiErrors.CustomFieldNotFound);
        }

        if (field is null)
        {
            if (folder.CustomFields.Count >= MaxCustomFields)
            {
                return Conflict(ApiErrors.TooManyCustomFields(MaxCustomFields));
            }

            field = new CustomField { Id = Guid.NewGuid(), FolderId = id, CreatedAtUtc = DateTime.UtcNow };
            Db.CustomFields.Add(field);
        }

        field.Name = name;
        field.Labels = string.Join('\n', labels);
        field.Type = request.Type;
        await Db.SaveChangesAsync(ct);
        return Ok(ToDto(field));
    }

    private async Task<(VirtualFolder? Folder, ObjectResult? Problem)> LoadOwnFolderWithFieldsAsync(Guid id, CancellationToken ct)
    {
        var userId = CurrentUserId;
        var folder = await Db.Folders
            .AccessibleTo(userId)
            .Include(f => f.CustomFields)
            .SingleOrDefaultAsync(f => f.Id == id, ct);
        return folder is null ? (null, NotFound(ApiErrors.FolderNotFound))
            : folder.CreatedByUserId != userId ? (null, OwnerOnly())
            : (folder, null);
    }

    private static CustomFieldDto ToDto(CustomField field) =>
        new(field.Id, field.Name, CustomFieldReader.SplitLabels(field.Labels).ToList(), field.Type);

    private ObjectResult OwnerOnly() =>
        StatusCode(StatusCodes.Status403Forbidden, ApiErrors.FolderOwnerOnly);

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugNonAlphanumericRegex();
}
