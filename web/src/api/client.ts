import type { Corners } from '../capture/perspective';
import type {
  AuthResponse,
  ConfirmedDocumentCategory,
  ConfirmTypeResponse,
  DocumentDetailDto,
  ApiKeyDto,
  CustomFieldDto,
  DocumentExportFormat,
  DocumentSummaryDto,
  DuplicateDocumentDto,
  FolderDto,
  FolderMemberDto,
  LanguageHint,
  LockStateDto,
  LoginRequest,
  ModelMetricsDto,
  ReadingAccuracyDto,
  RegisterRequest,
  ReviewQueueDto,
  SearchResultDto,
  UpdateLineItemDto,
  WebhookDto,
  UserDto,
} from '../types/api';

export const STORAGE_KEY = 'glyphledger_auth_session_v1';

export class ApiError extends Error {
  status: number;
  lockState?: LockStateDto;
  duplicate?: DuplicateDocumentDto;
  /** Which of the errors in ApiErrors.cs this is, for a text in the user's language. */
  code?: string;
  args: Record<string, string> = {};
  /** False when the server sent no explanation. */
  hasMessage = true;

  constructor(message: string, status: number, lockState?: LockStateDto, duplicate?: DuplicateDocumentDto) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.lockState = lockState;
    this.duplicate = duplicate;
  }
}

export function loadStoredSession(): AuthResponse | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as AuthResponse;
    if (!parsed?.accessToken || !parsed?.refreshToken || !parsed?.user) {
      return null;
    }
    return parsed;
  } catch {
    return null;
  }
}

export function saveStoredSession(session: AuthResponse | null): void {
  try {
    if (!session) {
      localStorage.removeItem(STORAGE_KEY);
    } else {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(session));
    }
  } catch {
    // Ignore storage quota / private mode failures
  }
}

export function buildProtectedImageUrl(imageUrl: string, accessToken: string | null): string {
  if (!accessToken) return imageUrl;
  const separator = imageUrl.includes('?') ? '&' : '?';
  return `${imageUrl}${separator}access_token=${encodeURIComponent(accessToken)}`;
}

type SessionListener = (session: AuthResponse | null) => void;
const listeners = new Set<SessionListener>();
let refreshPromise: Promise<AuthResponse | null> | null = null;

export function subscribeSessionChange(listener: SessionListener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

function notifySessionListeners(session: AuthResponse | null): void {
  saveStoredSession(session);
  for (const listener of listeners) {
    listener(session);
  }
}

async function parseErrorResponse(res: Response): Promise<ApiError> {
  let message: string | undefined;
  let code: string | undefined;
  let args: Record<string, string> | undefined;
  let lockState: LockStateDto | undefined;
  let duplicate: DuplicateDocumentDto | undefined;

  try {
    const contentType = res.headers.get('content-type') ?? '';
    if (contentType.includes('application/json')) {
      const data = (await res.json()) as {
        message?: string;
        code?: string;
        args?: Record<string, string> | null;
        title?: string;
        lockState?: LockStateDto;
        duplicate?: DuplicateDocumentDto;
        isLocked?: boolean;
        documentId?: string;
      };
      if (data?.message) {
        message = data.message;
      } else if (data?.title) {
        message = data.title;
      }
      code = data?.code;
      args = data?.args ?? undefined;
      duplicate = data?.duplicate;
      if (data?.lockState) {
        lockState = data.lockState;
      } else if (typeof data?.isLocked === 'boolean' && data?.documentId) {
        lockState = data as unknown as LockStateDto;
      }
    } else if (contentType.includes('text/plain')) {
      const text = await res.text();
      if (text.trim()) {
        message = text.trim();
      }
    }
  } catch {
    // Use fallback status message
  }

  const error = new ApiError(message ?? `Request failed (${res.status})`, res.status, lockState, duplicate);
  error.hasMessage = message !== undefined;
  error.code = code;
  error.args = args ?? {};
  return error;
}

/** Refresh tokens are single-use, so only one tab may rotate the shared session at a time. */
function withCrossTabLock<T>(task: () => Promise<T>): Promise<T> {
  // navigator.locks only exists in secure contexts (HTTPS or localhost).
  return 'locks' in navigator
    ? (navigator.locks.request('glyphledger-session-refresh', task) as Promise<T>)
    : task();
}

async function refreshActiveSession(staleAccessToken?: string): Promise<AuthResponse | null> {
  if (refreshPromise) {
    return refreshPromise;
  }

  refreshPromise = withCrossTabLock(async () => {
    const current = loadStoredSession();
    if (!current?.refreshToken) {
      notifySessionListeners(null);
      return null;
    }

    if (staleAccessToken && current.accessToken !== staleAccessToken) {
      // Another tab already rotated the session.
      notifySessionListeners(current);
      return current;
    }

    try {
      const res = await fetch('/api/auth/refresh', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ refreshToken: current.refreshToken }),
      });

      if (!res.ok) {
        const latest = loadStoredSession();
        if (latest && latest.refreshToken !== current.refreshToken) {
          notifySessionListeners(latest);
          return latest;
        }
        // Only a rejected token ends the session; a 5xx during a deploy must not log users out.
        if (res.status === 401) {
          notifySessionListeners(null);
        }
        return null;
      }

      const next = (await res.json()) as AuthResponse;
      notifySessionListeners(next);
      return next;
    } catch {
      return null;
    }
  }).finally(() => {
    refreshPromise = null;
  });

  return refreshPromise;
}

async function requestRaw(
  path: string,
  init: RequestInit = {},
  options: { auth?: boolean; retryOn401?: boolean } = {},
): Promise<Response> {
  const { auth = true, retryOn401 = true } = options;
  const headers = new Headers(init.headers);
  const usedAccessToken = auth ? loadStoredSession()?.accessToken : undefined;

  if (usedAccessToken) {
    headers.set('Authorization', `Bearer ${usedAccessToken}`);
  }

  const res = await fetch(path, { ...init, headers });

  if (res.status === 401 && auth && retryOn401) {
    const refreshed = await refreshActiveSession(usedAccessToken);
    if (refreshed?.accessToken) {
      const retryHeaders = new Headers(init.headers);
      retryHeaders.set('Authorization', `Bearer ${refreshed.accessToken}`);
      return fetch(path, { ...init, headers: retryHeaders });
    }
  }

  return res;
}

async function requestJson<T>(
  path: string,
  init: RequestInit = {},
  options: { auth?: boolean } = {},
): Promise<T> {
  const headers = new Headers(init.headers);
  if (init.body && !(init.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  const res = await requestRaw(path, { ...init, headers }, options);
  if (!res.ok) {
    throw await parseErrorResponse(res);
  }

  if (res.status === 204) {
    return undefined as T;
  }

  // Some accepted requests, such as a webhook test, answer without a body.
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

/** Prefers the RFC 5987 `filename*` so names such as "lična karta" survive the download. */
export function parseDownloadFileName(disposition: string): string | null {
  const encoded = /filename\*=UTF-8''([^;]+)/i.exec(disposition)?.[1];
  if (encoded) {
    try {
      return decodeURIComponent(encoded.trim());
    } catch {
      // Fall through to the plain filename
    }
  }
  return /filename="?([^";]+)"?/i.exec(disposition)?.[1] ?? null;
}

async function downloadFile(path: string, fallbackName: string): Promise<void> {
  const res = await requestRaw(path);
  if (!res.ok) {
    throw await parseErrorResponse(res);
  }

  const url = URL.createObjectURL(await res.blob());
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download =
    parseDownloadFileName(res.headers.get('content-disposition') ?? '') ?? fallbackName;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  URL.revokeObjectURL(url);
}

export const apiClient = {
  refreshSession(staleAccessToken: string): Promise<AuthResponse | null> {
    return refreshActiveSession(staleAccessToken);
  },

  async login(payload: LoginRequest): Promise<AuthResponse> {
    const res = await requestJson<AuthResponse>(
      '/api/auth/login',
      { method: 'POST', body: JSON.stringify(payload) },
      { auth: false },
    );
    notifySessionListeners(res);
    return res;
  },

  async register(payload: RegisterRequest): Promise<AuthResponse> {
    const res = await requestJson<AuthResponse>(
      '/api/auth/register',
      { method: 'POST', body: JSON.stringify(payload) },
      { auth: false },
    );
    notifySessionListeners(res);
    return res;
  },

  async logout(refreshToken: string | null): Promise<void> {
    try {
      if (refreshToken) {
        await requestRaw(
          '/api/auth/logout',
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ refreshToken }),
          },
          { auth: false, retryOn401: false },
        );
      }
    } finally {
      notifySessionListeners(null);
    }
  },

  getMe(): Promise<UserDto> {
    return requestJson<UserDto>('/api/auth/me');
  },

  async changePassword(currentPassword: string, newPassword: string): Promise<void> {
    notifySessionListeners(
      await requestJson<AuthResponse>('/api/account/password', {
        method: 'POST',
        body: JSON.stringify({ currentPassword, newPassword }),
      }),
    );
  },

  async deleteAccount(password: string): Promise<void> {
    await requestJson<void>('/api/account', { method: 'DELETE', body: JSON.stringify({ password }) });
    notifySessionListeners(null);
  },

  getApiKeys(): Promise<ApiKeyDto[]> {
    return requestJson<ApiKeyDto[]>('/api/account/keys');
  },

  createApiKey(name: string): Promise<{ details: ApiKeyDto; key: string }> {
    return requestJson('/api/account/keys', { method: 'POST', body: JSON.stringify({ name }) });
  },

  revokeApiKey(id: string): Promise<void> {
    return requestJson<void>(`/api/account/keys/${encodeURIComponent(id)}`, { method: 'DELETE' });
  },

  getWebhooks(): Promise<WebhookDto[]> {
    return requestJson<WebhookDto[]>('/api/account/webhooks');
  },

  createWebhook(url: string): Promise<{ details: WebhookDto; secret: string }> {
    return requestJson('/api/account/webhooks', { method: 'POST', body: JSON.stringify({ url }) });
  },

  deleteWebhook(id: string): Promise<void> {
    return requestJson<void>(`/api/account/webhooks/${encodeURIComponent(id)}`, { method: 'DELETE' });
  },

  testWebhook(id: string): Promise<void> {
    return requestJson<void>(`/api/account/webhooks/${encodeURIComponent(id)}/test`, { method: 'POST' });
  },

  getFolders(): Promise<FolderDto[]> {
    return requestJson<FolderDto[]>('/api/folders');
  },

  createFolder(name: string): Promise<FolderDto> {
    return requestJson<FolderDto>('/api/folders', {
      method: 'POST',
      body: JSON.stringify({ name }),
    });
  },

  deleteFolder(id: string): Promise<void> {
    return requestJson<void>(`/api/folders/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    });
  },

  getFolderDocuments(folderId: string): Promise<DocumentSummaryDto[]> {
    return requestJson<DocumentSummaryDto[]>(
      `/api/folders/${encodeURIComponent(folderId)}/documents`,
    );
  },

  uploadDocuments(
    folderId: string,
    languageHint: LanguageHint,
    files: File[],
    allowDuplicate = false,
  ): Promise<DocumentDetailDto[]> {
    const formData = new FormData();
    formData.append('folderId', folderId);
    formData.append('languageHint', languageHint);
    formData.append('allowDuplicate', String(allowDuplicate));
    for (const file of files) {
      formData.append('files', file);
    }
    return requestJson<DocumentDetailDto[]>('/api/documents', {
      method: 'POST',
      body: formData,
    });
  },

  /** Where the sheet is in a small copy of a photo, or null when that is not clear. */
  async findPageCorners(preview: Blob): Promise<Corners | null> {
    const formData = new FormData();
    formData.append('file', preview, 'photo.jpg');
    const { corners } = await requestJson<{ corners: [number, number][] | null }>('/api/documents/page-corners', {
      method: 'POST',
      body: formData,
    });
    return corners && (corners.map(([x, y]) => ({ x, y })) as Corners);
  },

  getDocument(id: string): Promise<DocumentDetailDto> {
    return requestJson<DocumentDetailDto>(`/api/documents/${encodeURIComponent(id)}`);
  },

  deleteDocument(id: string): Promise<void> {
    return requestJson<void>(`/api/documents/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    });
  },

  reanalyzeDocument(id: string, languageHint?: LanguageHint): Promise<DocumentDetailDto> {
    return requestJson<DocumentDetailDto>(
      `/api/documents/${encodeURIComponent(id)}/reanalyze`,
      {
        method: 'POST',
        body: JSON.stringify({ languageHint: languageHint ?? null }),
      },
    );
  },

  acquireLock(id: string): Promise<LockStateDto> {
    return requestJson<LockStateDto>(`/api/documents/${encodeURIComponent(id)}/lock`, {
      method: 'POST',
    });
  },

  releaseLock(id: string): Promise<LockStateDto> {
    return requestJson<LockStateDto>(`/api/documents/${encodeURIComponent(id)}/unlock`, {
      method: 'POST',
    });
  },

  updateDocumentLines(id: string, lines: UpdateLineItemDto[]): Promise<DocumentDetailDto> {
    return requestJson<DocumentDetailDto>(`/api/documents/${encodeURIComponent(id)}/lines`, {
      method: 'PUT',
      body: JSON.stringify({ lines }),
    });
  },

  confirmDocumentType(
    id: string,
    confirmedType: ConfirmedDocumentCategory,
  ): Promise<ConfirmTypeResponse> {
    return requestJson<ConfirmTypeResponse>(
      `/api/documents/${encodeURIComponent(id)}/confirm-type`,
      {
        method: 'POST',
        body: JSON.stringify({ confirmedType }),
      },
    );
  },

  async exportDocument(
    id: string,
    format: DocumentExportFormat,
    fallbackBaseName = 'document',
  ): Promise<void> {
    await downloadFile(
      `/api/documents/${encodeURIComponent(id)}/export?format=${format}`,
      `${fallbackBaseName}.${format}`,
    );
  },

  exportFolder(id: string, format: 'csv' | 'xlsx'): Promise<void> {
    return downloadFile(
      `/api/folders/${encodeURIComponent(id)}/export?format=${format}`,
      `folder.${format}`,
    );
  },

  addFolderMember(folderId: string, usernameOrEmail: string): Promise<FolderMemberDto> {
    return requestJson<FolderMemberDto>(`/api/folders/${encodeURIComponent(folderId)}/members`, {
      method: 'POST',
      body: JSON.stringify({ usernameOrEmail }),
    });
  },

  /** Changes the field with the given id, or adds a new one when it is null. */
  saveCustomField(folderId: string, id: string | null, field: Omit<CustomFieldDto, 'id'>): Promise<CustomFieldDto> {
    return requestJson<CustomFieldDto>(
      `/api/folders/${encodeURIComponent(folderId)}/fields${id ? `/${encodeURIComponent(id)}` : ''}`,
      { method: id ? 'PUT' : 'POST', body: JSON.stringify(field) },
    );
  },

  deleteCustomField(folderId: string, id: string): Promise<void> {
    return requestJson<void>(
      `/api/folders/${encodeURIComponent(folderId)}/fields/${encodeURIComponent(id)}`,
      { method: 'DELETE' },
    );
  },

  removeFolderMember(folderId: string, userId: string): Promise<void> {
    return requestJson<void>(
      `/api/folders/${encodeURIComponent(folderId)}/members/${encodeURIComponent(userId)}`,
      { method: 'DELETE' },
    );
  },

  updateDocumentFields(
    id: string,
    fields: Record<string, string | null>,
  ): Promise<DocumentDetailDto> {
    return requestJson<DocumentDetailDto>(`/api/documents/${encodeURIComponent(id)}/fields`, {
      method: 'PUT',
      body: JSON.stringify({ fields }),
    });
  },

  getReviewQueue(): Promise<ReviewQueueDto> {
    return requestJson<ReviewQueueDto>('/api/review');
  },

  checkLine(lineId: string, text: string): Promise<void> {
    return requestJson<void>(`/api/review/${encodeURIComponent(lineId)}`, {
      method: 'POST',
      body: JSON.stringify({ text }),
    });
  },

  getReadingAccuracy(): Promise<ReadingAccuracyDto> {
    return requestJson<ReadingAccuracyDto>('/api/review/accuracy');
  },

  search(query: string): Promise<SearchResultDto[]> {
    return requestJson<SearchResultDto[]>(`/api/search?q=${encodeURIComponent(query)}`);
  },

  getMlMetrics(): Promise<ModelMetricsDto> {
    return requestJson<ModelMetricsDto>('/api/ml/metrics');
  },

  retrainMlModel(): Promise<ModelMetricsDto> {
    return requestJson<ModelMetricsDto>('/api/ml/retrain', {
      method: 'POST',
    });
  },
};
