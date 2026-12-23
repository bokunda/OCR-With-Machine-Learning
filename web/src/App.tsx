import { useEffect, type ReactNode } from 'react';
import { BrowserRouter, Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { AppLayout } from './components/layout/AppLayout';
import { AuthProvider, useAuth } from './context/AuthContext';
import { useLanguage } from './i18n';
import { AccountPage } from './pages/AccountPage';
import { AnalyticsPage } from './pages/AnalyticsPage';
import { AuthPage } from './pages/AuthPage';
import { DocumentStudioPage } from './pages/DocumentStudioPage';
import { LandingPage } from './pages/LandingPage';
import { ReviewPage } from './pages/ReviewPage';
import { SearchPage } from './pages/SearchPage';
import { WorkspacePage } from './pages/WorkspacePage';

function ProtectedRoute({ children }: { children: ReactNode }) {
  const { isAuthenticated } = useAuth();
  if (!isAuthenticated) {
    return <Navigate to="/auth" replace />;
  }
  return <>{children}</>;
}

function PublicOnlyRoute({ children }: { children: ReactNode }) {
  const { isAuthenticated } = useAuth();
  if (isAuthenticated) {
    return <Navigate to="/review" replace />;
  }
  return <>{children}</>;
}

/** Tells browsers and screen readers the language of the page. */
function DocumentLanguage() {
  const { pathname } = useLocation();
  const chosen = useLanguage();
  const language = pathname === '/' ? 'en' : /^\/sr\/?$/.test(pathname) ? 'sr' : chosen;
  useEffect(() => {
    document.documentElement.lang = language === 'sr' ? 'sr-Latn' : 'en';
  }, [language]);
  return null;
}

export function App() {
  return (
    <AuthProvider>
      <BrowserRouter>
        <DocumentLanguage />
        <Routes>
          <Route
            path="/"
            element={
              <PublicOnlyRoute>
                <LandingPage language="en" />
              </PublicOnlyRoute>
            }
          />
          <Route
            path="/sr"
            element={
              <PublicOnlyRoute>
                <LandingPage language="sr" />
              </PublicOnlyRoute>
            }
          />
          <Route
            path="/auth"
            element={
              <PublicOnlyRoute>
                <AuthPage />
              </PublicOnlyRoute>
            }
          />
          <Route
            element={
              <ProtectedRoute>
                <AppLayout />
              </ProtectedRoute>
            }
          >
            <Route path="/review" element={<ReviewPage />} />
            <Route path="/search" element={<SearchPage />} />
            <Route path="/workspace" element={<WorkspacePage />} />
            <Route path="/documents/:id" element={<DocumentStudioPage />} />
            <Route path="/account" element={<AccountPage />} />
            <Route path="/analytics" element={<AnalyticsPage />} />
          </Route>
          <Route path="*" element={<Navigate to="/review" replace />} />
        </Routes>
      </BrowserRouter>
    </AuthProvider>
  );
}

export default App;
