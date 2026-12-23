using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;

namespace GlyphLedger.Infrastructure.Collaboration;

/// <summary>
/// Thread-safe in-memory tracker for document viewer presence and 15-minute exclusive edit locks.
/// </summary>
public sealed class InMemoryDocumentLockTracker : IDocumentLockTracker
{
    private static readonly TimeSpan LockTtl = TimeSpan.FromMinutes(15);

    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<Guid, DocumentState> _documents = [];
    private readonly Dictionary<string, HashSet<Guid>> _connectionDocuments = [];

    public InMemoryDocumentLockTracker() : this(TimeProvider.System)
    {
    }

    public InMemoryDocumentLockTracker(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public IReadOnlyList<ViewerPresenceDto> JoinDocument(
        Guid documentId,
        string connectionId,
        Guid userId,
        string username)
    {
        lock (_gate)
        {
            var state = GetOrCreateState(documentId);
            state.Viewers[connectionId] = new ViewerEntry(userId, username);

            if (!_connectionDocuments.TryGetValue(connectionId, out var docs))
            {
                docs = [];
                _connectionDocuments[connectionId] = docs;
            }

            docs.Add(documentId);
            return GetDistinctViewers(state);
        }
    }

    public (IReadOnlyList<ViewerPresenceDto> Viewers, bool LockReleased) LeaveDocument(
        Guid documentId,
        string connectionId)
    {
        lock (_gate)
        {
            if (_connectionDocuments.TryGetValue(connectionId, out var docs))
            {
                docs.Remove(documentId);
                if (docs.Count == 0)
                {
                    _connectionDocuments.Remove(connectionId);
                }
            }

            if (!_documents.TryGetValue(documentId, out var state))
            {
                return ([], false);
            }

            var result = RemoveConnectionFromDocument(documentId, state, connectionId);
            return result;
        }
    }

    public IReadOnlyList<(Guid DocumentId, IReadOnlyList<ViewerPresenceDto> Viewers, bool LockReleased)> Disconnect(
        string connectionId)
    {
        lock (_gate)
        {
            if (!_connectionDocuments.Remove(connectionId, out var docIds) || docIds.Count == 0)
            {
                return [];
            }

            var updates = new List<(Guid DocumentId, IReadOnlyList<ViewerPresenceDto> Viewers, bool LockReleased)>(docIds.Count);
            foreach (var docId in docIds)
            {
                if (_documents.TryGetValue(docId, out var state))
                {
                    var (viewers, lockReleased) = RemoveConnectionFromDocument(docId, state, connectionId);
                    updates.Add((docId, viewers, lockReleased));
                }
            }

            return updates;
        }
    }

    public (bool Acquired, LockStateDto State) TryAcquireLock(
        Guid documentId,
        Guid userId,
        string username,
        string connectionId)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var state = GetOrCreateState(documentId);
            PruneExpiredLock(state, now);

            if (state.Lock is null || state.Lock.UserId == userId)
            {
                var boundConnectionId = ResolveLockConnectionId(state, userId, connectionId);
                state.Lock = new ActiveLock(userId, username, boundConnectionId, now);
                return (true, ToLockStateDto(documentId, state.Lock));
            }

            return (false, ToLockStateDto(documentId, state.Lock));
        }
    }

    public LockStateDto ReleaseLock(Guid documentId, Guid userId)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (!_documents.TryGetValue(documentId, out var state))
            {
                return EmptyLockState(documentId);
            }

            PruneExpiredLock(state, now);
            if (state.Lock is not null && state.Lock.UserId == userId)
            {
                state.Lock = null;
            }

            var dto = ToLockStateDto(documentId, state.Lock);
            CleanupIfEmpty(documentId, state);
            return dto;
        }
    }

    public LockStateDto GetLockState(Guid documentId)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (!_documents.TryGetValue(documentId, out var state))
            {
                return EmptyLockState(documentId);
            }

            PruneExpiredLock(state, now);
            var dto = ToLockStateDto(documentId, state.Lock);
            CleanupIfEmpty(documentId, state);
            return dto;
        }
    }

    public bool CanUserEdit(Guid documentId, Guid userId)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (!_documents.TryGetValue(documentId, out var state))
            {
                return true;
            }

            PruneExpiredLock(state, now);
            var canEdit = state.Lock is null || state.Lock.UserId == userId;
            CleanupIfEmpty(documentId, state);
            return canEdit;
        }
    }

    private (IReadOnlyList<ViewerPresenceDto> Viewers, bool LockReleased) RemoveConnectionFromDocument(
        Guid documentId,
        DocumentState state,
        string connectionId)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        PruneExpiredLock(state, now);

        state.Viewers.Remove(connectionId);

        var lockReleased = false;
        if (state.Lock is not null && string.Equals(state.Lock.ConnectionId, connectionId, StringComparison.Ordinal))
        {
            // Keep lock if the same user still has another active viewer connection on this document
            var userStillConnected = state.Viewers.Values.Any(v => v.UserId == state.Lock.UserId);
            if (!userStillConnected)
            {
                state.Lock = null;
                lockReleased = true;
            }
            else
            {
                var replacementConn = state.Viewers.First(kv => kv.Value.UserId == state.Lock.UserId).Key;
                state.Lock = state.Lock with { ConnectionId = replacementConn };
            }
        }

        var viewers = GetDistinctViewers(state);
        CleanupIfEmpty(documentId, state);
        return (viewers, lockReleased);
    }

    private DocumentState GetOrCreateState(Guid documentId)
    {
        if (!_documents.TryGetValue(documentId, out var state))
        {
            state = new DocumentState();
            _documents[documentId] = state;
        }

        return state;
    }

    private void CleanupIfEmpty(Guid documentId, DocumentState state)
    {
        if (state.Viewers.Count == 0 && state.Lock is null)
        {
            _documents.Remove(documentId);
        }
    }

    private static string ResolveLockConnectionId(DocumentState state, Guid userId, string incomingConnectionId)
    {
        if (!IsRestConnection(incomingConnectionId))
        {
            return incomingConnectionId;
        }

        // Preserve existing non-REST SignalR connection binding when refreshing a lock over REST.
        if (state.Lock is not null
            && state.Lock.UserId == userId
            && !IsRestConnection(state.Lock.ConnectionId))
        {
            return state.Lock.ConnectionId;
        }

        // If the user already has an active SignalR viewer connection on this document, bind to it.
        var activeViewerConn = state.Viewers
            .FirstOrDefault(kv => kv.Value.UserId == userId && !IsRestConnection(kv.Key))
            .Key;
        return activeViewerConn ?? incomingConnectionId;
    }

    private static bool IsRestConnection(string connectionId) =>
        connectionId.StartsWith("rest:", StringComparison.Ordinal);

    private static void PruneExpiredLock(DocumentState state, DateTime nowUtc)
    {
        if (state.Lock is not null && nowUtc - state.Lock.AcquiredAtUtc >= LockTtl)
        {
            state.Lock = null;
        }
    }

    private static IReadOnlyList<ViewerPresenceDto> GetDistinctViewers(DocumentState state) =>
        state.Viewers.Values
            .GroupBy(v => v.UserId)
            .Select(g => new ViewerPresenceDto(g.Key, g.First().Username))
            .OrderBy(v => v.Username, StringComparer.OrdinalIgnoreCase)
            .ThenBy(v => v.UserId)
            .ToList();

    private static LockStateDto EmptyLockState(Guid documentId) =>
        new(documentId, false, null, null, null);

    private static LockStateDto ToLockStateDto(Guid documentId, ActiveLock? activeLock) =>
        activeLock is null
            ? EmptyLockState(documentId)
            : new LockStateDto(documentId, true, activeLock.UserId, activeLock.Username, activeLock.AcquiredAtUtc);

    private sealed class DocumentState
    {
        public Dictionary<string, ViewerEntry> Viewers { get; } = [];
        public ActiveLock? Lock { get; set; }
    }

    private sealed record ViewerEntry(Guid UserId, string Username);

    private sealed record ActiveLock(Guid UserId, string Username, string ConnectionId, DateTime AcquiredAtUtc);
}
