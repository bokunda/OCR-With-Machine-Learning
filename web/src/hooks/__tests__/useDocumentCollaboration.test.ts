import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useDocumentCollaboration } from '../useDocumentCollaboration';

const hub = vi.hoisted(() => ({
  builds: 0,
  handlers: {} as Record<string, (payload: unknown) => void>,
  invoke: vi.fn(async () => undefined),
}));

vi.mock('@microsoft/signalr', () => {
  class HubConnectionBuilder {
    withUrl() {
      return this;
    }
    withAutomaticReconnect() {
      return this;
    }
    configureLogging() {
      return this;
    }
    build() {
      hub.builds += 1;
      return {
        state: 'Connected',
        on: (name: string, handler: (payload: unknown) => void) => {
          hub.handlers[name] = handler;
        },
        onreconnecting: () => {},
        onreconnected: () => {},
        onclose: () => {},
        start: async () => {},
        stop: async () => {},
        invoke: hub.invoke,
      };
    }
  }
  return {
    HubConnectionBuilder,
    HubConnectionState: { Connected: 'Connected' },
    LogLevel: { Warning: 3 },
  };
});

describe('useDocumentCollaboration', () => {
  beforeEach(() => {
    hub.builds = 0;
    hub.invoke.mockClear();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it('keeps the connection, and with it the edit lock, when the access token is refreshed', async () => {
    const { result, rerender } = renderHook(
      ({ token }) => useDocumentCollaboration({ documentId: 'doc-1', accessToken: token }),
      { initialProps: { token: 'first' } },
    );
    await waitFor(() => expect(result.current.isHubConnected).toBe(true));

    rerender({ token: 'second' });

    expect(hub.builds).toBe(1);
    expect(hub.invoke).not.toHaveBeenCalledWith('LeaveDocument', 'doc-1');
  });

  it('clears a lock locally once its 15 minutes are over', async () => {
    vi.useFakeTimers();
    const { result } = renderHook(() =>
      useDocumentCollaboration({ documentId: 'doc-1', accessToken: 'token' }),
    );
    act(() =>
      hub.handlers.LockUpdated({
        documentId: 'DOC-1',
        isLocked: true,
        lockedByUserId: 'u2',
        lockedByUsername: 'alice',
        acquiredAtUtc: new Date().toISOString(),
      }),
    );
    expect(result.current.lockState?.isLocked).toBe(true);

    act(() => {
      vi.advanceTimersByTime(15 * 60_000);
    });
    expect(result.current.lockState?.isLocked).toBe(false);
  });
});
