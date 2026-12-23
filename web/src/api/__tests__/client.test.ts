import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { AuthResponse } from '../../types/api';
import { apiClient, loadStoredSession, parseDownloadFileName, saveStoredSession } from '../client';

const session = (n: number): AuthResponse => ({
  accessToken: `access-${n}`,
  refreshToken: `refresh-${n}`,
  expiresAtUtc: '2030-01-01T00:00:00Z',
  user: { id: 'u1', username: 'demo', email: 'demo@example.test', firstName: 'D', lastName: 'R' },
});

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });

describe('session refresh', () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal('fetch', fetchMock);
    saveStoredSession(session(1));
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    localStorage.clear();
  });

  it('refreshes once on 401 and retries with the new token', async () => {
    fetchMock
      .mockResolvedValueOnce(json({}, 401))
      .mockResolvedValueOnce(json(session(2)))
      .mockResolvedValueOnce(json([]));

    await expect(apiClient.getFolders()).resolves.toEqual([]);
    const retryHeaders = new Headers(fetchMock.mock.calls[2][1]?.headers);
    expect(retryHeaders.get('Authorization')).toBe('Bearer access-2');
  });

  it('adopts a session another tab already rotated instead of logging out', async () => {
    fetchMock.mockImplementationOnce(async () => {
      saveStoredSession(session(2)); // the other tab won the race
      return json({}, 401);
    });

    await expect(apiClient.refreshSession('access-1')).resolves.toEqual(session(2));
    expect(loadStoredSession()).toEqual(session(2));
  });

  it('keeps the session on a server error and clears it on a rejected token', async () => {
    fetchMock.mockResolvedValueOnce(json({}, 502));
    await apiClient.refreshSession('access-1');
    expect(loadStoredSession()).toEqual(session(1));

    fetchMock.mockResolvedValueOnce(json({}, 401));
    await apiClient.refreshSession('access-1');
    expect(loadStoredSession()).toBeNull();
  });

  it('does not surface an HTML gateway page as an error message', async () => {
    fetchMock.mockResolvedValueOnce(
      new Response('<html>Bad Gateway</html>', {
        status: 502,
        headers: { 'content-type': 'text/html' },
      }),
    );
    await expect(apiClient.getFolders()).rejects.toThrow('Request failed (502)');
  });
});

describe('parseDownloadFileName', () => {
  it('prefers the UTF-8 name and falls back to the plain one', () => {
    expect(
      parseDownloadFileName(
        "attachment; filename=\"li_na karta.md\"; filename*=UTF-8''li%C4%8Dna%20karta.md",
      ),
    ).toBe('lična karta.md');
    expect(parseDownloadFileName('attachment; filename=report.json')).toBe('report.json');
    expect(parseDownloadFileName('')).toBeNull();
  });
});
