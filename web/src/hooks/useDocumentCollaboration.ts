import { useCallback, useEffect, useRef, useState } from 'react';
import {
  HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from '@microsoft/signalr';
import type {
  DocumentDetailDto,
  LockStateDto,
  ViewerPresenceDto,
} from '../types/api';

export type CollaborationStatus = 'disconnected' | 'connecting' | 'connected' | 'reconnecting';

interface UseDocumentCollaborationOptions {
  documentId: string | undefined;
  accessToken: string | null;
  onDocumentUpdated?: (document: DocumentDetailDto) => void;
}

export function useDocumentCollaboration({
  documentId,
  accessToken,
  onDocumentUpdated,
}: UseDocumentCollaborationOptions) {
  const [viewers, setViewers] = useState<ViewerPresenceDto[]>([]);
  const [lockState, setLockState] = useState<LockStateDto | null>(null);
  const [connectionStatus, setConnectionStatus] =
    useState<CollaborationStatus>('disconnected');

  const connectionRef = useRef<HubConnection | null>(null);
  const accessTokenRef = useRef(accessToken);
  accessTokenRef.current = accessToken;

  const onDocumentUpdatedRef = useRef(onDocumentUpdated);
  onDocumentUpdatedRef.current = onDocumentUpdated;

  useEffect(() => {
    if (!documentId || !accessToken) {
      setConnectionStatus('disconnected');
      setViewers([]);
      return;
    }

    let cancelled = false;
    setConnectionStatus('connecting');

    const connection = new HubConnectionBuilder()
      .withUrl('/hubs/documents', {
        accessTokenFactory: () => accessTokenRef.current ?? '',
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000])
      .configureLogging(LogLevel.Warning)
      .build();

    connectionRef.current = connection;

    connection.on('PresenceUpdated', (nextViewers: ViewerPresenceDto[]) => {
      if (!cancelled) {
        setViewers(nextViewers);
      }
    });

    connection.on('LockUpdated', (nextLock: LockStateDto) => {
      if (!cancelled && nextLock.documentId === documentId) {
        setLockState(nextLock);
      }
    });

    connection.on('DocumentUpdated', (updatedDoc: DocumentDetailDto) => {
      if (!cancelled && updatedDoc.id === documentId) {
        onDocumentUpdatedRef.current?.(updatedDoc);
      }
    });

    connection.onreconnecting(() => {
      if (!cancelled) setConnectionStatus('reconnecting');
    });

    connection.onreconnected(async () => {
      if (cancelled) return;
      setConnectionStatus('connected');
      try {
        await connection.invoke('JoinDocument', documentId);
      } catch {
        // Ignore transient rejoin failures
      }
    });

    connection.onclose(() => {
      if (!cancelled) setConnectionStatus('disconnected');
    });

    (async () => {
      try {
        await connection.start();
        if (cancelled) return;
        setConnectionStatus('connected');
        await connection.invoke('JoinDocument', documentId);
      } catch {
        if (!cancelled) {
          setConnectionStatus('disconnected');
        }
      }
    })();

    return () => {
      cancelled = true;
      const activeConn = connectionRef.current;
      connectionRef.current = null;
      if (activeConn) {
        if (activeConn.state === HubConnectionState.Connected) {
          void activeConn
            .invoke('LeaveDocument', documentId)
            .catch(() => {})
            .finally(() => activeConn.stop().catch(() => {}));
        } else {
          void activeConn.stop().catch(() => {});
        }
      }
    };
  }, [documentId, accessToken]);

  const acquireLockViaHub = useCallback(async (): Promise<LockStateDto | null> => {
    const conn = connectionRef.current;
    if (!documentId || !conn || conn.state !== HubConnectionState.Connected) {
      return null;
    }
    const state = await conn.invoke<LockStateDto>('AcquireLock', documentId);
    setLockState(state);
    return state;
  }, [documentId]);

  const releaseLockViaHub = useCallback(async (): Promise<LockStateDto | null> => {
    const conn = connectionRef.current;
    if (!documentId || !conn || conn.state !== HubConnectionState.Connected) {
      return null;
    }
    const state = await conn.invoke<LockStateDto>('ReleaseLock', documentId);
    setLockState(state);
    return state;
  }, [documentId]);

  return {
    viewers,
    lockState,
    setLockState,
    connectionStatus,
    isHubConnected: connectionStatus === 'connected',
    acquireLockViaHub,
    releaseLockViaHub,
  };
}
