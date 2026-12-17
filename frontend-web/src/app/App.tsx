import { QueryClientProvider } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes } from 'react-router-dom';
import { AppLayout } from '../components/AppLayout';
import { ErrorBoundary } from '../components/ErrorBoundary';
import { AuthProvider } from '../features/auth/AuthProvider';
import { PasswordChangeGate } from '../features/auth/PasswordChangeGate';
import { TwoFactorGate } from '../features/auth/TwoFactorGate';
import { ChangePasswordPage } from '../features/auth/pages/ChangePasswordPage';
import { LoginPage } from '../features/auth/pages/LoginPage';
import { SecuritySettingsPage } from '../features/auth/two-factor/pages/SecuritySettingsPage';
import { TwoFactorChallengePage } from '../features/auth/two-factor/pages/TwoFactorChallengePage';
import { CreateIncidentPage } from '../features/incidents/pages/CreateIncidentPage';
import { IncidentDetailPage } from '../features/incidents/pages/IncidentDetailPage';
import { IncidentsListPage } from '../features/incidents/pages/IncidentsListPage';
import { AccountDeletedPage } from '../features/privacy/pages/AccountDeletedPage';
import { PrivacySettingsPage } from '../features/privacy/pages/PrivacySettingsPage';
import { TaxonomySettingsPage } from '../features/taxonomy/pages/TaxonomySettingsPage';
import { UsersPage } from '../features/users/pages/UsersPage';
import { createQueryClient } from '../lib/query-client';
import { HomePage } from '../pages/HomePage';

/**
 * Composición del shell (T7.1 + spec 003 T7 + spec 004 WEB-01): providers (React
 * Query), error boundary y rutas. El router (BrowserRouter) lo aporta main.tsx;
 * los tests usan MemoryRouter alrededor de este componente.
 *
 * - `/login`, `/login/2fa` y `/change-password` viven FUERA de los gates: son las
 *   pantallas del propio flujo de sesión (el backend exime `auth/*` +
 *   `me/change-password` de ambos gates, matriz S-01; el desafío 2FA además es
 *   pre-sesión: no hay cookie que refrescar).
 * - `PasswordChangeGate` envuelve el shell autenticado: con el flag activo,
 *   CUALQUIER ruta hija redirige a `/change-password` (H6/US-6). Anidado dentro,
 *   `TwoFactorGate` hace lo propio hacia `/settings/security` (US-3 de 004): la
 *   precedencia UI replica la del backend (password > 2FA), y el destino del
 *   gate 2FA queda exceptuado de su propio guard para no bloquearse a sí mismo.
 * - WEB-02/T8 añade `/settings/privacy` (export + borrado RGPD) dentro de los
 *   gates y `/account-deleted` como pantalla pública del ciclo de sesión.
 * - Spec 006 (T5) añade el board de incidencias: `/incidents` (lista),
 *   `/incidents/new` (crear) y `/incidents/:id` (detalle read-only) dentro de
 *   los gates y `AppLayout`, mismo patrón que la familia de 004/005.
 * - La autoridad sigue siendo el backend (403 por BD cada petición); los guards
 *   son UX, nunca control de autorización.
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
            <Route path="/login/2fa" element={<TwoFactorChallengePage />} />
            <Route path="/change-password" element={<ChangePasswordPage />} />
            {/* WEB-02/T8: confirmación pública post-borrado RGPD — sin sesión que
                mostrar tras el 204, vive fuera de los gates como el resto de
                pantallas del ciclo de sesión. */}
            <Route path="/account-deleted" element={<AccountDeletedPage />} />
            <Route element={<PasswordChangeGate />}>
              <Route element={<TwoFactorGate />}>
                <Route element={<AppLayout />}>
                  <Route index element={<HomePage />} />
                  {/* Spec 006 (T5): board compartido del tenant (D3) — lista, alta y
                      detalle read-only (D7). Visible a toda sesión: Reporter/Agent/
                      Admin tienen Incident:View/Create (catálogo 003); la autoridad
                      son los permisos en el backend (403 → paneles traducidos). */}
                  <Route path="incidents" element={<IncidentsListPage />} />
                  <Route path="incidents/new" element={<CreateIncidentPage />} />
                  <Route path="incidents/:id" element={<IncidentDetailPage />} />
                  <Route path="users" element={<UsersPage />} />
                  <Route path="settings/security" element={<SecuritySettingsPage />} />
                  <Route path="settings/privacy" element={<PrivacySettingsPage />} />
                  {/* Spec 005 (T5): Configuración → Taxonomía (solo TenantAdmin por gate
                      de UI + permiso Tenant:Configure en el backend), misma familia de
                      rutas /settings/*. */}
                  <Route path="settings/taxonomy" element={<TaxonomySettingsPage />} />
                  <Route path="*" element={<Navigate to="/" replace />} />
                </Route>
              </Route>
            </Route>
          </Routes>
        </AuthProvider>
      </ErrorBoundary>
    </QueryClientProvider>
  );
}
