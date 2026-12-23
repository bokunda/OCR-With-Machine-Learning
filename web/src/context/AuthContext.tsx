import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import {
  apiClient,
  loadStoredSession,
  STORAGE_KEY,
  subscribeSessionChange,
} from '../api/client';
import type { AuthResponse, LoginRequest, RegisterRequest, UserDto } from '../types/api';

interface AuthContextValue {
  session: AuthResponse | null;
  user: UserDto | null;
  accessToken: string | null;
  isAuthenticated: boolean;
  login: (payload: LoginRequest) => Promise<AuthResponse>;
  register: (payload: RegisterRequest) => Promise<AuthResponse>;
  logout: () => Promise<void>;
}

const REFRESH_LEAD_MS = 60_000;
const MIN_REFRESH_DELAY_MS = 30_000;

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<AuthResponse | null>(() => loadStoredSession());

  useEffect(() => {
    const unsubscribe = subscribeSessionChange(setSession);
    const handleStorage = (e: StorageEvent) => {
      if (e.key === STORAGE_KEY || e.key === null) {
        setSession(loadStoredSession());
      }
    };
    window.addEventListener('storage', handleStorage);
    return () => {
      unsubscribe();
      window.removeEventListener('storage', handleStorage);
    };
  }, []);

  // Page images and the SignalR hub carry the token outside fetch, where no 401 retry can renew it,
  // so refresh shortly before it expires. The minimum delay prevents a loop on skewed client clocks.
  useEffect(() => {
    if (!session) return;
    const remaining = Date.parse(session.expiresAtUtc) - Date.now() - REFRESH_LEAD_MS;
    const timer = window.setTimeout(
      () => void apiClient.refreshSession(session.accessToken),
      Math.max(MIN_REFRESH_DELAY_MS, remaining || 0),
    );
    return () => window.clearTimeout(timer);
  }, [session]);

  const login = useCallback((payload: LoginRequest) => {
    return apiClient.login(payload);
  }, []);

  const register = useCallback((payload: RegisterRequest) => {
    return apiClient.register(payload);
  }, []);

  const logout = useCallback(async () => {
    const refreshToken = loadStoredSession()?.refreshToken ?? null;
    await apiClient.logout(refreshToken);
  }, []);

  const value = useMemo<AuthContextValue>(
    () => ({
      session,
      user: session?.user ?? null,
      accessToken: session?.accessToken ?? null,
      isAuthenticated: Boolean(session?.accessToken && session?.user),
      login,
      register,
      logout,
    }),
    [session, login, register, logout],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used inside an AuthProvider');
  }
  return ctx;
}
