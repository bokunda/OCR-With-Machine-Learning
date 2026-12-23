using GlyphLedger.Api.Hubs;
using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Auth;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Seeding;
using GlyphLedger.Infrastructure.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

/// <summary>What people can do with their own account. Both actions ask for the password again.</summary>
[Route("api/account")]
[EnableRateLimiting(RateLimitPolicies.Login)]
public sealed class AccountController(
    GlyphLedgerDbContext db,
    IDocumentLockTracker lockTracker,
    IPasswordHasher<User> passwordHasher,
    SessionIssuer sessions,
    IFileStorageService fileStorage,
    IAiEngineClient aiClient,
    IHubContext<DocumentLockHub> hubContext,
    ILogger<AccountController> logger) : ApiControllerBase(db, lockTracker)
{
    /// <summary>Signs out every other device and returns a new session for this one.</summary>
    [HttpPost("password")]
    public async Task<ActionResult<AuthResponse>> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        var (user, problem) = await ConfirmPasswordAsync(request.CurrentPassword, ct);
        if (user is null)
        {
            return problem!;
        }

        if (PasswordRules.FindProblem(request.NewPassword) is { } weakness)
        {
            return BadRequest(new { message = weakness });
        }

        user.PasswordHash = passwordHasher.HashPassword(user, request.NewPassword);
        var now = DateTime.UtcNow;
        var openSessions = await Db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ToListAsync(ct);
        openSessions.ForEach(t => t.RevokedAtUtc = now);

        var response = sessions.Stage(user);
        await Db.SaveChangesAsync(ct);
        return Ok(response);
    }

    /// <summary>
    /// Deletes the account with its folders, documents, files and what it taught the model.
    /// Documents it added to other people's folders stay with those people.
    /// </summary>
    [HttpDelete]
    public async Task<IActionResult> DeleteAccount([FromBody] DeleteAccountRequest request, CancellationToken ct)
    {
        var (user, problem) = await ConfirmPasswordAsync(request.Password, ct);
        if (user is null)
        {
            return problem!;
        }

        var folders = await Db.Folders
            .Where(f => f.CreatedByUserId == user.Id)
            .Include(f => f.Documents)
            .ThenInclude(d => d.Pages)
            .AsSplitQuery()
            .ToListAsync(ct);
        var documents = folders.SelectMany(f => f.Documents).ToList();

        if (documents.Find(d => !LockTracker.CanUserEdit(d.Id, user.Id)) is { } lockedDocument)
        {
            return Conflict(new
            {
                message = $"Someone is editing '{lockedDocument.OriginalFileName}' in one of your folders. Try again when they are done."
            });
        }

        try
        {
            await aiClient.RemoveActiveLearningSamplesAsync(user.Id.ToString(), ct);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Account {UserId} was not deleted because the AI engine is unavailable.", user.Id);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "The account was not deleted, because the reading service did not answer. Try again in a moment."
            });
        }

        var editing = await Db.Documents.Where(d => d.LockedByUserId == user.Id).Select(d => d.Id).ToListAsync(ct);

        Db.Folders.RemoveRange(folders);
        Db.Users.Remove(user);
        await Db.SaveChangesAsync(ct);

        foreach (var documentId in editing)
        {
            var state = LockTracker.ReleaseLock(documentId, user.Id);
            await hubContext.Clients.Group(DocumentLockHub.GroupName(documentId))
                .SendAsync("LockUpdated", state, CancellationToken.None);
        }

        await fileStorage.DeleteBestEffortAsync(documents, logger);
        return NoContent();
    }

    private async Task<(User? User, ActionResult? Problem)> ConfirmPasswordAsync(string? password, CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return (null, Unauthorized());
        }

        if (DemoDataSeeder.IsDemoAccount(user))
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "The demo account is shared, so it cannot be changed or deleted."
            }));
        }

        // Not 401: the web app would take that for an expired session.
        return string.IsNullOrEmpty(password)
            || passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed
                ? (null, BadRequest(new { message = "The current password is not correct." }))
                : (user, null);
    }
}
