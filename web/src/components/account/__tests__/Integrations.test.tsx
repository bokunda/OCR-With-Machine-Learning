import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../../api/client';
import type { ApiKeyDto, WebhookDeliveryDto } from '../../../types/api';
import { ApiKeys } from '../ApiKeys';
import { Webhooks } from '../Webhooks';

const key: ApiKeyDto = {
  id: 'k1',
  name: 'Invoices script',
  prefix: 'glk_abc123',
  createdAtUtc: '2026-01-02T10:00:00Z',
  lastUsedAtUtc: null,
};

const delivery: WebhookDeliveryDto = {
  id: 'd1',
  event: 'document.ready',
  status: 'Delivered',
  attempts: 1,
  statusCode: 200,
  error: null,
  createdAtUtc: '2026-01-02T10:00:00Z',
  nextAttemptAtUtc: null,
};

describe('integrations', () => {
  afterEach(() => vi.restoreAllMocks());

  it('shows a new key once and revokes it after asking', async () => {
    vi.spyOn(apiClient, 'getApiKeys').mockResolvedValue([]);
    vi.spyOn(apiClient, 'createApiKey').mockResolvedValue({ details: key, key: 'glk_abc123-the-rest' });
    const revoke = vi.spyOn(apiClient, 'revokeApiKey').mockResolvedValue();
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    render(<ApiKeys />);

    fireEvent.change(screen.getByRole('textbox'), { target: { value: ' Invoices script ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create key' }));
    expect(await screen.findByText('glk_abc123-the-rest')).toBeInTheDocument();
    expect(apiClient.createApiKey).toHaveBeenCalledWith('Invoices script');
    fireEvent.click(screen.getByRole('button', { name: 'I saved it' }));
    expect(screen.queryByText('glk_abc123-the-rest')).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Revoke Invoices script' }));
    await waitFor(() => expect(screen.queryByText('Invoices script')).toBeNull());
    expect(revoke).toHaveBeenCalledWith('k1');
  });

  it('accepts an answer without a body', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 202 })));
    await expect(apiClient.testWebhook('w1')).resolves.toBeUndefined();
    vi.unstubAllGlobals();
  });

  it('says how each delivery went', async () => {
    vi.spyOn(apiClient, 'getWebhooks').mockResolvedValue([
      {
        id: 'w1',
        url: 'https://hooks.example.com/in',
        createdAtUtc: '2026-01-01T00:00:00Z',
        deliveries: [
          delivery,
          { ...delivery, id: 'd2', status: 'Failed', error: 'status', statusCode: 500, attempts: 6 },
          { ...delivery, id: 'd3', status: 'Pending', error: 'timeout', nextAttemptAtUtc: '2026-01-02T10:05:00Z' },
          { ...delivery, id: 'd4', status: 'Pending', attempts: 0, statusCode: null },
        ],
      },
    ]);
    render(<Webhooks />);
    expect(await screen.findByText('Delivered')).toBeInTheDocument();
    expect(screen.getByText('Given up: the server answered 500.')).toBeInTheDocument();
    expect(screen.getByText(/^Failed: no answer in time\. Next try at /)).toBeInTheDocument();
    expect(screen.getByText('Waiting to be sent')).toBeInTheDocument();
  });
});
