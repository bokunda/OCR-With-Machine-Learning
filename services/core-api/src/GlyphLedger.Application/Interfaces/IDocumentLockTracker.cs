using GlyphLedger.Application.DTOs;

namespace GlyphLedger.Application.Interfaces;

public interface IDocumentLockTracker
{
    IReadOnlyList<ViewerPresenceDto> JoinDocument(
        Guid documentId,
        string connectionId,
        Guid userId,
        string username);

    (IReadOnlyList<ViewerPresenceDto> Viewers, bool LockReleased) LeaveDocument(
        Guid documentId,
        string connectionId);

    IReadOnlyList<(Guid DocumentId, IReadOnlyList<ViewerPresenceDto> Viewers, bool LockReleased)> Disconnect(
        string connectionId);

    (bool Acquired, LockStateDto State) TryAcquireLock(
        Guid documentId,
        Guid userId,
        string username,
        string connectionId);

    LockStateDto ReleaseLock(Guid documentId, Guid userId);

    LockStateDto GetLockState(Guid documentId);

    bool CanUserEdit(Guid documentId, Guid userId);
}
