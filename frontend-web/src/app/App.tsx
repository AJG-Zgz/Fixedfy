import { QueryClientProvider } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes } from 'react-router-dom';
import { AppLayout } from '../components/AppLayout';
import { ErrorBoundary } from '../components/ErrorBoundary';
import { AuthProvider } from '../features/auth/AuthProvider';
import { PasswordChangeGate } from '../features/auth/PasswordChangeGate';
import { ChangePasswordPage } from '../features/auth/pages/ChangePasswordPage';
import { LoginPage } from '../features/auth/pages/LoginPage';
import { UsersPage } from '../features/users/pages/UsersPage';
import { createQueryClient } from '../lib/query-client';
import { HomePage } from '../pages/HomePage';

/**
 * Composición del shell (T7.1 + spec 003 T7): providers (React Query), error
 * boundary y rutas. El router (BrowserRouter) lo aporta main.tsx; los tests usan
 * MemoryRouter alrededor de este componente.
 *
 * - `/login` y `/change-password` viven FUERA del gate: son las pantallas del
 *   propio flujo de sesión (el backend exime `me/change-password` y
 *   `auth/refresh|logout` del `403 PasswordChangeRequired`).
 * - `PasswordChangeGate` envuelve el shell autenticado: con el flag activo,
 *   CUALQUIER ruta hija redirige a `/change-password` (navegación bloqueada
 *   hasta completar el cambio, H6/US-6). La autoridad sigue siendo el backend;
 *   el guard es UX.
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
            <Route path="/change-password" element={<ChangePasswordPage />} />
            <Route element={<PasswordChangeGate />}>
              <Route element={<AppLayout />}>
                <Route index element={<HomePage />} />
                <Route path="users" element={<UsersPage />} />
                <Route path="*" element={<Navigate to="/" replace />} />
              </Route>
            </Route>
          </Routes>
        </AuthProvider>
      </ErrorBoundary>
    </QueryClientProvider>
  );
}
