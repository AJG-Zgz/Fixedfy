import { QueryClientProvider } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes } from 'react-router-dom';
import { AppLayout } from '../components/AppLayout';
import { ErrorBoundary } from '../components/ErrorBoundary';
import { AuthProvider } from '../features/auth/AuthProvider';
import { LoginPage } from '../features/auth/pages/LoginPage';
import { createQueryClient } from '../lib/query-client';
import { HomePage } from '../pages/HomePage';

/**
 * Composición del shell (T7.1): providers (React Query), error boundary y
 * rutas. El router (BrowserRouter) lo aporta main.tsx; los tests usan
 * MemoryRouter alrededor de este componente.
 */
export function App() {
  const [queryClient] = useState(createQueryClient);
  const { i18n } = useTranslation();

  // El título del documento sigue al idioma activo sin recargar (P4).
  useEffect(() => {
    const updateTitle = (): void => {
      document.title = i18n.t('app.title');
    };
    updateTitle();
    i18n.on('languageChanged', updateTitle);
    return () => {
      i18n.off('languageChanged', updateTitle);
    };
  }, [i18n]);

  return (
    <QueryClientProvider client={queryClient}>
      <ErrorBoundary>
        <AuthProvider>
          <Routes>
            <Route path="/login" element={<LoginPage />} />
            <Route element={<AppLayout />}>
              <Route index element={<HomePage />} />
              <Route path="*" element={<Navigate to="/" replace />} />
            </Route>
          </Routes>
        </AuthProvider>
      </ErrorBoundary>
    </QueryClientProvider>
  );
}
