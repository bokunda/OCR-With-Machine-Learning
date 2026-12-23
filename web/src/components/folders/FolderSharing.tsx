import { useState, type FormEvent } from 'react';
import { apiClient } from '../../api/client';
import { useAuth } from '../../context/AuthContext';
import type { FolderDto } from '../../types/api';
import { errorText, useT, type Messages } from '../../i18n';

interface FolderSharingProps {
  folder: FolderDto;
  onChanged: () => void;
  onDelete: () => void;
}

/** Who can open the folder. The owner invites and removes people; anyone else can leave. */
export function FolderSharing({ folder, onChanged, onDelete }: FolderSharingProps) {
  const t = useT();
  const { user } = useAuth();
  const [open, setOpen] = useState(false);
  const [identifier, setIdentifier] = useState('');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const run = async (action: () => Promise<unknown>, fallback: (t: Messages) => string) => {
    setSaving(true);
    setError(null);
    try {
      await action();
      setIdentifier('');
      onChanged();
    } catch (err) {
      setError(errorText(err, fallback));
    } finally {
      setSaving(false);
    }
  };

  const handleAdd = (e: FormEvent) => {
    e.preventDefault();
    if (!identifier.trim()) return;
    void run(() => apiClient.addFolderMember(folder.id, identifier.trim()), (m) => m.sharing.addFailed);
  };

  const handleRemove = (userId: string) =>
    void run(() => apiClient.removeFolderMember(folder.id, userId), (m) => m.sharing.removeFailed);

  const handleLeave = () => {
    if (user && window.confirm(t.sharing.confirmLeave(folder.name))) {
      handleRemove(user.id);
    }
  };

  const others = folder.members.map((m) => (m.userId === user?.id ? t.sharing.you : m.username)).join(', ');

  return (
    <div className="mt-2 text-soft">
      <p className="flex flex-wrap items-baseline gap-x-4 gap-y-1">
        <span>
          {folder.isOwner
            ? others
              ? t.sharing.yoursShared(others)
              : t.sharing.onlyYou
            : t.sharing.ownedBy(folder.createdByUsername, others)}
        </span>
        {folder.isOwner ? (
          <>
            <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)} className="link">
              {open ? t.sharing.closeSharing : t.sharing.share}
            </button>
            <button type="button" onClick={onDelete} className="link hover:text-poor">
              {t.sharing.deleteFolder}
            </button>
          </>
        ) : (
          <button type="button" disabled={saving} onClick={handleLeave} className="link">
            {t.sharing.leave}
          </button>
        )}
      </p>

      {open && folder.isOwner && (
        <div className="mt-4 max-w-md border-l-[6px] border-double border-margin pl-4 text-ink">
          <form onSubmit={handleAdd} className="flex items-center gap-4">
            <input
              type="text"
              aria-label={t.sharing.identifier}
              autoFocus
              autoCapitalize="none"
              maxLength={256}
              value={identifier}
              onChange={(e) => setIdentifier(e.target.value)}
              placeholder={t.sharing.identifier}
              className="field"
            />
            <button type="submit" disabled={saving} className="btn">
              {t.sharing.add}
            </button>
          </form>
          <p className="mt-2 text-sm text-soft">{t.sharing.rights}</p>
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
                    aria-label={t.common.removeNamed(member.username)}
                    className="link text-soft"
                  >
                    {t.common.remove}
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
