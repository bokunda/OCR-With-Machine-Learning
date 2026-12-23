using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Hubs;

/// <summary>
/// Real-time SignalR hub coordinating per-document viewer presence, 15-minute edit locks, and live document updates.
/// </summary>
[Authorize]
public sealed class DocumentLockHub(
    IDocumentLockTracker lockTracker,
    GlyphLedgerDbContext db) : Hub
{
    public static string GroupName(Guid documentId) => $"doc:{documentId}";

    public async Task JoinDocument(Guid documentId)
    {
        var (userId, username) = GetCallerIdentity();
        await EnsureAccessAsync(documentId, userId);
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(documentId), Context.ConnectionAborted);

        var viewers = lockTracker.JoinDocument(documentId, Context.ConnectionId, userId, username);
        var lockState = lockTracker.GetLockState(documentId);

        await Clients.Group(GroupName(documentId)).SendAsync("PresenceUpdated", viewers, Context.ConnectionAborted);
        await Clients.Caller.SendAsync("LockUpdated", lockState, Context.ConnectionAborted);
    }

    public async Task LeaveDocument(Guid documentId)
    {
        var (viewers, lockReleased) = lockTracker.LeaveDocument(documentId, Context.ConnectionId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(documentId), Context.ConnectionAborted);
        await Clients.Group(GroupName(documentId)).SendAsync("PresenceUpdated", viewers, Context.ConnectionAborted);

        if (lockReleased)
        {
            await SyncDatabaseLockAsync(documentId, null, null, CancellationToken.None);
            await Clients.Group(GroupName(documentId))
                .SendAsync("LockUpdated", lockTracker.GetLockState(documentId), Context.ConnectionAborted);
        }
    }

    public async Task<LockStateDto> AcquireLock(Guid documentId)
    {
        var (userId, username) = GetCallerIdentity();
        await EnsureAccessAsync(documentId, userId);
        var (acquired, state) = lockTracker.TryAcquireLock(documentId, userId, username, Context.ConnectionId);

        if (acquired)
        {
            await SyncDatabaseLockAsync(documentId, state.LockedByUserId, state.AcquiredAtUtc, Context.ConnectionAborted);
            await Clients.Group(GroupName(documentId)).SendAsync("LockUpdated", state, Context.ConnectionAborted);
        }
        else
        {
            await Clients.Caller.SendAsync("LockUpdated", state, Context.ConnectionAborted);
        }

        return state;
    }

    public async Task<LockStateDto> ReleaseLock(Guid documentId)
    {
        var (userId, _) = GetCallerIdentity();
        var state = lockTracker.ReleaseLock(documentId, userId);

        if (!state.IsLocked)
        {
            await SyncDatabaseLockAsync(documentId, null, null, Context.ConnectionAborted);
        }

        await Clients.Group(GroupName(documentId)).SendAsync("LockUpdated", state, Context.ConnectionAborted);
        return state;
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var updates = lockTracker.Disconnect(Context.ConnectionId);
        foreach (var (documentId, viewers, lockReleased) in updates)
        {
            await Clients.Group(GroupName(documentId)).SendAsync("PresenceUpdated", viewers);
            if (lockReleased)
            {
                await SyncDatabaseLockAsync(documentId, null, null, CancellationToken.None);
                await Clients.Group(GroupName(documentId))
                    .SendAsync("LockUpdated", lockTracker.GetLockState(documentId));
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    private async Task EnsureAccessAsync(Guid documentId, Guid userId)
    {
        if (!await db.Documents.AccessibleTo(userId).AnyAsync(d => d.Id == documentId, Context.ConnectionAborted))
        {
            throw new HubException("Document not found.");
        }
    }

    private (Guid UserId, string Username) GetCallerIdentity()
    {
        var rawUserId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? Context.User?.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (!Guid.TryParse(rawUserId, out var userId))
        {
            throw new HubException("Authenticated user identity is missing.");
        }

        var username = Context.User?.FindFirstValue(ClaimTypes.Name)
            ?? Context.User?.FindFirstValue(JwtRegisteredClaimNames.UniqueName)
            ?? userId.ToString();

        return (userId, username);
    }

    private async Task SyncDatabaseLockAsync(
        Guid documentId,
        Guid? lockedByUserId,
        DateTime? acquiredAtUtc,
        CancellationToken ct)
    {
        var doc = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null)
        {
            return;
        }

        doc.LockedByUserId = lockedByUserId;
        doc.LockAcquiredAtUtc = acquiredAtUtc;
        await db.SaveChangesAsync(ct);
    }
}
