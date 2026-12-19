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

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<AuthResponse | null>(() => loadStoredSession());

  useEffect(() => {
    return subscribeSessionChange(setSession);
  }, []);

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
