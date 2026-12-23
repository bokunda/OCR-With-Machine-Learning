import { useEffect, useState, type FormEvent } from 'react';
import { apiClient } from '../../api/client';
import { errorText, useT } from '../../i18n';
import type { ApiKeyDto } from '../../types/api';
import { ShownOnce } from './ShownOnce';

export const API_GUIDE_URL = 'https://github.com/bokunda/glyphledger/blob/master/docs/API.md';

export function ApiKeys() {
  const t = useT();
  const [keys, setKeys] = useState<ApiKeyDto[] | null>(null);
  const [name, setName] = useState('');
  const [secret, setSecret] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    apiClient
      .getApiKeys()
      .then(setKeys)
      .catch((err: unknown) => setError(errorText(err, (t) => t.integrations.loadFailed)));
  }, []);

  const handleCreate = async (e: FormEvent) => {
    e.preventDefault();
    if (!name.trim()) return;
    setSaving(true);
    setError(null);
    try {
      const created = await apiClient.createApiKey(name.trim());
      setKeys((current) => [...(current ?? []), created.details]);
      setSecret(created.key);
      setName('');
    } catch (err) {
      setError(errorText(err, (t) => t.integrations.saveFailed));
    } finally {
      setSaving(false);
    }
  };

  const handleRevoke = async (key: ApiKeyDto) => {
    if (!window.confirm(t.integrations.confirmRevoke(key.name))) return;
    setError(null);
    try {
      await apiClient.revokeApiKey(key.id);
      setKeys((current) => current?.filter((k) => k.id !== key.id) ?? null);
    } catch (err) {
      setError(errorText(err, (t) => t.integrations.removeFailed));
    }
  };

  const day = (value: string) => new Date(value).toLocaleDateString(t.locale);

  return (
    <section aria-labelledby="keys-title" className="min-w-0">
      <h2 id="keys-title" className="heading text-4xl">
        {t.integrations.keysTitle}
      </h2>
      <p className="mt-2 max-w-[52ch] text-soft">
        {t.integrations.keysIntro}{' '}
        <a href={API_GUIDE_URL} target="_blank" rel="noreferrer" className="link">
          {t.integrations.guide}
        </a>
      </p>

      {secret && <ShownOnce label={t.integrations.keyOnce} value={secret} onClose={() => setSecret(null)} />}

      {keys && keys.length > 0 && (
        <ul className="mt-5 border-t border-rule">
          {keys.map((key) => (
            <li key={key.id} className="flex items-baseline justify-between gap-4 border-b border-rule py-2">
              <span className="min-w-0 break-words">
                <span className="font-semibold">{key.name}</span>{' '}
                <span className="font-mono text-sm text-soft">{key.prefix}…</span>
                <span className="block text-sm text-soft">
                  {t.integrations.created(day(key.createdAtUtc))}{', '}
                  {key.lastUsedAtUtc ? t.integrations.lastUsed(day(key.lastUsedAtUtc)) : t.integrations.neverUsed}
                </span>
              </span>
              <button
                type="button"
                aria-label={t.integrations.revokeNamed(key.name)}
                onClick={() => void handleRevoke(key)}
                className="link text-soft hover:text-poor"
              >
                {t.integrations.revoke}
              </button>
            </li>
          ))}
        </ul>
      )}

      <form onSubmit={(e) => void handleCreate(e)} className="mt-5 flex max-w-md items-center gap-4">
        <input
          type="text"
          aria-label={t.integrations.keyName}
          placeholder={t.integrations.keyName}
          maxLength={60}
          value={name}
          onChange={(e) => setName(e.target.value)}
          className="field"
        />
        <button type="submit" disabled={saving} className="btn shrink-0">
          {t.integrations.createKey}
        </button>
      </form>
      {error && (
        <p role="alert" className="notice notice-error mt-4">
          {error}
        </p>
      )}
    </section>
  );
}
