import { useState, type FormEvent } from 'react';
import { apiClient } from '../../api/client';
import { errorText, useT, type Messages } from '../../i18n';
import type { CustomFieldDto, CustomFieldType, FolderDto } from '../../types/api';

const TYPES: CustomFieldType[] = ['Text', 'Number', 'Date'];

interface Draft {
  id: string | null;
  name: string;
  labels: string;
  type: CustomFieldType;
}

const EMPTY: Draft = { id: null, name: '', labels: '', type: 'Text' };

/** The values the owner wants read from every document in the folder. Members see them but cannot change them. */
export function FolderFields({ folder, onChanged }: { folder: FolderDto; onChanged: () => void }) {
  const t = useT();
  const [open, setOpen] = useState(false);
  const [draft, setDraft] = useState<Draft>(EMPTY);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (!folder.isOwner && folder.customFields.length === 0) return null;

  const run = async (action: () => Promise<unknown>, fallback: (t: Messages) => string) => {
    setSaving(true);
    setError(null);
    try {
      await action();
      setDraft(EMPTY);
      onChanged();
    } catch (err) {
      setError(errorText(err, fallback));
    } finally {
      setSaving(false);
    }
  };

  const handleSave = (e: FormEvent) => {
    e.preventDefault();
    if (!draft.name.trim()) return;
    const field = { name: draft.name.trim(), labels: draft.labels.split(','), type: draft.type };
    void run(() => apiClient.saveCustomField(folder.id, draft.id, field), (m) => m.folderFields.saveFailed);
  };

  const handleRemove = (field: CustomFieldDto) => {
    if (window.confirm(t.folderFields.confirmRemove(field.name))) {
      void run(() => apiClient.deleteCustomField(folder.id, field.id), (m) => m.folderFields.removeFailed);
    }
  };

  return (
    <div className="mt-1 text-soft">
      <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)} className="link">
        {open ? t.folderFields.close : t.folderFields.open(folder.customFields.length)}
      </button>

      {open && (
        <div className="mt-4 max-w-xl border-l-[6px] border-double border-margin pl-4 text-ink">
          <p className="text-sm text-soft">{t.folderFields.hint}</p>
          {folder.customFields.length > 0 && (
            <ul className="mt-3 border-t border-rule">
              {folder.customFields.map((field) => (
                <li
                  key={field.id}
                  className="flex flex-wrap items-baseline justify-between gap-x-4 border-b border-rule py-1.5"
                >
                  <span className="min-w-0 break-words">
                    <span className="font-semibold">{field.name}</span>{' '}
                    <span className="text-sm text-soft">
                      {t.folderFields.types[field.type]}, {t.folderFields.lookedFor(field.labels.join(', '))}
                    </span>
                  </span>
                  {folder.isOwner && (
                    <span className="flex gap-4">
                      <button
                        type="button"
                        disabled={saving}
                        aria-label={t.fields.editNamed(field.name)}
                        onClick={() =>
                          setDraft({ id: field.id, name: field.name, labels: field.labels.join(', '), type: field.type })
                        }
                        className="link text-soft"
                      >
                        {t.common.edit}
                      </button>
                      <button
                        type="button"
                        disabled={saving}
                        aria-label={t.common.removeNamed(field.name)}
                        onClick={() => handleRemove(field)}
                        className="link text-soft"
                      >
                        {t.common.remove}
                      </button>
                    </span>
                  )}
                </li>
              ))}
            </ul>
          )}

          {folder.isOwner && (
            <form onSubmit={handleSave} className="mt-4 grid gap-4 sm:grid-cols-[1fr_8rem]">
              <label className="block">
                <span className="text-sm font-semibold">{t.folderFields.name}</span>
                <input
                  type="text"
                  required
                  maxLength={60}
                  value={draft.name}
                  onChange={(e) => setDraft({ ...draft, name: e.target.value })}
                  placeholder={t.folderFields.namePlaceholder}
                  className="field"
                />
              </label>
              <label className="block">
                <span className="text-sm font-semibold">{t.folderFields.type}</span>
                <select
                  value={draft.type}
                  onChange={(e) => setDraft({ ...draft, type: e.target.value as CustomFieldType })}
                  className="field"
                >
                  {TYPES.map((type) => (
                    <option key={type} value={type}>
                      {t.folderFields.types[type]}
                    </option>
                  ))}
                </select>
              </label>
              <label className="block sm:col-span-2">
                <span className="text-sm font-semibold">{t.folderFields.labels}</span>
                <input
                  type="text"
                  maxLength={900}
                  value={draft.labels}
                  onChange={(e) => setDraft({ ...draft, labels: e.target.value })}
                  placeholder={t.folderFields.labelsPlaceholder}
                  className="field"
                />
                <span className="mt-1 block text-sm text-soft">{t.folderFields.labelsHint}</span>
              </label>
              <div className="flex items-center gap-4">
                <button type="submit" disabled={saving} className="btn">
                  {draft.id ? t.common.save : t.folderFields.add}
                </button>
                {draft.id && (
                  <button type="button" onClick={() => setDraft(EMPTY)} className="link text-soft">
                    {t.common.cancel}
                  </button>
                )}
              </div>
            </form>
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
