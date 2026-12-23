import { useState, type FormEvent } from 'react';
import { apiClient, ApiError } from '../../api/client';
import { useAuth } from '../../context/AuthContext';
import type { FolderDto } from '../../types/api';

interface FolderSharingProps {
  folder: FolderDto;
  onChanged: () => void;
  onDelete: () => void;
}

/** Who can open the folder. The owner invites and removes people; anyone else can leave. */
export function FolderSharing({ folder, onChanged, onDelete }: FolderSharingProps) {
  const { user } = useAuth();
  const [open, setOpen] = useState(false);
  const [identifier, setIdentifier] = useState('');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const run = async (action: () => Promise<unknown>, fallback: string) => {
    setSaving(true);
    setError(null);
    try {
      await action();
      setIdentifier('');
      onChanged();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : fallback);
    } finally {
      setSaving(false);
    }
  };

  const handleAdd = (e: FormEvent) => {
    e.preventDefault();
    if (!identifier.trim()) return;
    void run(() => apiClient.addFolderMember(folder.id, identifier.trim()), 'Failed to share the folder.');
  };

  const handleRemove = (userId: string) =>
    void run(() => apiClient.removeFolderMember(folder.id, userId), 'Failed to remove the person.');

  const handleLeave = () => {
    if (user && window.confirm(`Leave "${folder.name}"? Only its owner can add you again.`)) {
      handleRemove(user.id);
    }
  };

  const others = folder.members.map((m) => (m.userId === user?.id ? 'you' : m.username)).join(', ');

  return (
    <div className="mt-2 text-soft">
      <p className="flex flex-wrap items-baseline gap-x-4 gap-y-1">
        <span>
          {folder.isOwner
            ? others
              ? `Yours, shared with ${others}.`
              : 'Only you can open this folder.'
            : `Owned by ${folder.createdByUsername}, shared with ${others}.`}
        </span>
        {folder.isOwner ? (
          <>
            <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)} className="link">
              {open ? 'Close sharing' : 'Share'}
            </button>
            <button type="button" onClick={onDelete} className="link hover:text-poor">
              Delete folder
            </button>
          </>
        ) : (
          <button type="button" disabled={saving} onClick={handleLeave} className="link">
            Leave folder
          </button>
        )}
      </p>

      {open && folder.isOwner && (
        <div className="mt-4 max-w-md border-l-[6px] border-double border-margin pl-4 text-ink">
          <form onSubmit={handleAdd} className="flex items-center gap-4">
            <input
              type="text"
              aria-label="Username or email"
              autoFocus
              autoCapitalize="none"
              maxLength={256}
              value={identifier}
              onChange={(e) => setIdentifier(e.target.value)}
              placeholder="Username or email"
              className="field"
            />
            <button type="submit" disabled={saving} className="btn">
              Add
            </button>
          </form>
          <p className="mt-2 text-sm text-soft">They can read, correct, upload and delete documents here.</p>
          {folder.members.length > 0 && (
            <ul className="mt-3 border-t border-rule">
              {folder.members.map((member) => (
                <li
                  key={member.userId}
                  className="flex items-baseline justify-between gap-4 border-b border-rule py-1.5"
                >
                  <span className="truncate font-semibold">{member.username}</span>
                  <button
                    type="button"
                    disabled={saving}
                    onClick={() => handleRemove(member.userId)}
                    aria-label={`Remove ${member.username}`}
                    className="link text-soft"
                  >
                    Remove
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}

      {error && (
        <p role="alert" className="mt-2 font-semibold text-poor">
          {error}
        </p>
      )}
    </div>
  );
}
