using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

/// <summary>Current-user lookup and the document checks shared by every signed-in endpoint.</summary>
[ApiController]
[Authorize]
public abstract class ApiControllerBase(GlyphLedgerDbContext db, IDocumentLockTracker lockTracker) : ControllerBase
{
    protected GlyphLedgerDbContext Db => db;
    protected IDocumentLockTracker LockTracker => lockTracker;

    /// <summary>The id in the token. Endpoints that write should also confirm that the account still exists.</summary>
    protected Guid CurrentUserId =>
        Guid.TryParse(
            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub),
            out var userId)
            ? userId
            : Guid.Empty;

    protected Task<User?> GetCurrentUserAsync(CancellationToken ct)
    {
        var userId = CurrentUserId;
        return db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);
    }

    protected IQueryable<Document> FullDocuments() => db.Documents
        .AccessibleTo(CurrentUserId)
        .Include(d => d.Folder)
        .Include(d => d.UploadedByUser)
        .Include(d => d.Pages)
        .Include(d => d.Lines)
        .AsSplitQuery();

    /// <summary>Loads a document for editing, or explains why it cannot be edited now.</summary>
    protected async Task<(Document? Document, ActionResult? Problem)> LoadForEditingAsync(Guid id, CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return (null, Unauthorized());
        }

        var doc = await FullDocuments().SingleOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null)
        {
            return (null, NotFound(new { message = "Document not found." }));
        }

        if (!lockTracker.CanUserEdit(id, user.Id))
        {
            return (null, LockedByOther(id));
        }

        return doc.Status is DocumentStatus.Pending or DocumentStatus.Processing
            ? (null, Conflict(new { message = "This document is still being read. Try again when it is ready." }))
            : (doc, null);
    }

    protected ConflictObjectResult LockedByOther(Guid id) => Conflict(new
    {
        message = "Document is currently locked by another user.",
        lockState = lockTracker.GetLockState(id)
    });

    protected static string SafeFileName(string rawName, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new StringBuilder(rawName.Length);
        foreach (var c in rawName)
        {
            cleaned.Append(invalid.Contains(c) ? '_' : c);
        }

        var name = cleaned.ToString().Trim();
        return name.Length == 0 ? fallback : name;
    }
}
