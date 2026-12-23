import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { apiClient } from '../../api/client';
import { errorText, useT, type Messages } from '../../i18n';
import type { WebhookDeliveryDto, WebhookDto } from '../../types/api';
import { ShownOnce } from './ShownOnce';

function outcome(t: Messages, delivery: WebhookDeliveryDto): string {
  if (delivery.status === 'Delivered') return t.integrations.delivered;
  const reason = delivery.error ? t.integrations.errors[delivery.error](delivery.statusCode ?? 0) : null;
  if (delivery.status === 'Failed') return t.integrations.gaveUp(reason ?? '');
  return reason && delivery.nextAttemptAtUtc
    ? t.integrations.willRetry(
        reason,
        new Date(delivery.nextAttemptAtUtc).toLocaleTimeString(t.locale, { hour: '2-digit', minute: '2-digit' }),
      )
    : t.integrations.waiting;
}

export function Webhooks() {
  const t = useT();
  const [webhooks, setWebhooks] = useState<WebhookDto[] | null>(null);
  const [url, setUrl] = useState('');
  const [secret, setSecret] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(
    () =>
      apiClient
        .getWebhooks()
        .then(setWebhooks)
        .catch((err: unknown) => setError(errorText(err, (t) => t.integrations.loadFailed))),
    [],
  );
  useEffect(() => void load(), [load]);

  const run = async (action: () => Promise<unknown>, fallback: (t: Messages) => string) => {
    setSaving(true);
    setError(null);
    try {
      await action();
      await load();
    } catch (err) {
      setError(errorText(err, fallback));
    } finally {
      setSaving(false);
    }
  };

  const handleCreate = (e: FormEvent) => {
    e.preventDefault();
    if (!url.trim()) return;
    void run(
      async () => {
        setSecret((await apiClient.createWebhook(url.trim())).secret);
        setUrl('');
      },
      (m) => m.integrations.saveFailed,
    );
  };

  const handleDelete = (webhook: WebhookDto) => {
    if (window.confirm(t.integrations.confirmDeleteWebhook(webhook.url))) {
      void run(() => apiClient.deleteWebhook(webhook.id), (m) => m.integrations.removeFailed);
    }
  };

  const handleTest = (webhook: WebhookDto) =>
    void run(
      async () => {
        await apiClient.testWebhook(webhook.id);
        // Most receivers answer within a second; "Refresh" is there for the rest.
        await new Promise((resolve) => setTimeout(resolve, 1200));
      },
      (m) => m.integrations.testFailed,
    );

  return (
    <section aria-labelledby="webhooks-title" className="min-w-0">
      <h2 id="webhooks-title" className="heading text-4xl">
        {t.integrations.webhooksTitle}
      </h2>
      <p className="mt-2 max-w-[52ch] text-soft">{t.integrations.webhooksIntro}</p>

      {secret && <ShownOnce label={t.integrations.secretOnce} value={secret} onClose={() => setSecret(null)} />}

      {webhooks?.map((webhook) => (
        <article key={webhook.id} className="mt-5 border-t border-rule pt-3">
          <h3 className="font-mono text-sm font-semibold break-all">{webhook.url}</h3>
          <p className="mt-1 flex flex-wrap gap-x-5 gap-y-1">
            <button type="button" disabled={saving} onClick={() => handleTest(webhook)} className="link">
              {t.integrations.sendTest}
            </button>
            <button type="button" disabled={saving} onClick={() => void load()} className="link text-soft">
              {t.integrations.refresh}
            </button>
            <button
              type="button"
              disabled={saving}
              onClick={() => handleDelete(webhook)}
              className="link text-soft hover:text-poor"
            >
              {t.common.remove}
            </button>
          </p>
          {webhook.deliveries.length === 0 ? (
            <p className="mt-2 text-sm text-soft">{t.integrations.noDeliveries}</p>
          ) : (
            <ul className="mt-2 text-sm">
              {webhook.deliveries.map((delivery) => (
                <li key={delivery.id} className="flex flex-wrap gap-x-4 border-t border-rule py-1">
                  <span className="font-mono text-soft">
                    {new Date(delivery.createdAtUtc).toLocaleString(t.locale, {
                      dateStyle: 'short',
                      timeStyle: 'short',
                    })}
                  </span>
                  <span className="font-mono">{delivery.event}</span>
                  <span className={delivery.status === 'Failed' ? 'text-poor' : 'text-soft'}>
                    {outcome(t, delivery)}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </article>
      ))}

      <form onSubmit={handleCreate} className="mt-5 flex max-w-md items-center gap-4">
        <input
          type="url"
          aria-label={t.integrations.webhookUrl}
          placeholder="https://"
          maxLength={500}
          value={url}
          onChange={(e) => setUrl(e.target.value)}
          className="field"
        />
        <button type="submit" disabled={saving} className="btn shrink-0">
          {t.integrations.addWebhook}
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
