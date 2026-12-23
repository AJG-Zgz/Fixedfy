import { NavLink, Outlet } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAuthStore } from '../features/auth/auth-store';
import { NotificationsBell } from '../features/notifications/components/NotificationsBell';
import { LanguageSwitcher } from './LanguageSwitcher';

/**
 * Layout raíz del shell: cabecera con título + navegación + selector de idioma y
 * <Outlet/>.
 *
 * La entrada «Usuarios» se muestra con sesión autenticada. La autoridad del
 * permiso `User:List` es el backend (resuelve la membership en BD por petición,
 * D5); el JWT no expone el rol, así que la UI no puede observarlo: si el usuario
 * no tiene permiso, `/users` recibe `403` y muestra el panel «sin permiso»
 * (decisión documentada en UsersPage). Ocultar el enlace sería cosmético, nunca
 * control de autorización (baseline: los controles visuales no autorizan).
 */
export function AppLayout() {
  const { t } = useTranslation();
  const status = useAuthStore((state) => state.status);
  const authenticated = status === 'authenticated';

  return (
    <div className="app-shell">
      <header className="app-header">
        <h1>{t('app.title')}</h1>
        {authenticated && (
          <nav className="app-nav" aria-label={t('nav.label')}>
            <NavLink to="/" end className="app-nav__link">
              {t('nav.home')}
            </NavLink>
            {/* Incidencias (spec 006 T5): board compartido del tenant (D3), visible a
                toda sesión — Reporter/Agent/Admin tienen Incident:View (catálogo 003).
                La autoridad del permiso es el backend por petición; el enlace nunca
                es control de autorización (AGENTS §3: los controles visuales no
                autorizan). */}
            <NavLink to="/incidents" className="app-nav__link">
              {t('nav.incidents')}
            </NavLink>
            <NavLink to="/users" className="app-nav__link">
              {t('users.title')}
            </NavLink>
            {/* Seguridad (spec 004 WEB-01): self-service, visible a toda sesión; la
                autoridad del gate 2FA la tiene el backend (403 por BD). */}
            <NavLink to="/settings/security" className="app-nav__link">
              {t('nav.security')}
            </NavLink>
            {/* Privacidad RGPD (spec 004 WEB-02): export + borrado de cuenta, mismo
                patrón self-service; la autoridad de los gates es el backend. */}
            <NavLink to="/settings/privacy" className="app-nav__link">
              {t('nav.privacy')}
            </NavLink>
            {/* Taxonomía (spec 005 T5): administración solo-TenantAdmin. El enlace se
                muestra con sesión (el JWT no expone rol, D5 de 003); la propia página
                sondea un endpoint admin-único y, si no es Admin, muestra el panel sin
                permiso sin renderizar la administración — UX; la autoridad es
                Tenant:Configure en el backend. */}
            <NavLink to="/settings/taxonomy" className="app-nav__link">
              {t('nav.taxonomy')}
            </NavLink>
          </nav>
        )}
        <LanguageSwitcher />
        {/* Campana de notificaciones (spec 009 T4, US-4): visible a toda sesión;
            el feed y el badge consultan SOLO lo propio (ownership RecipientUserId
            en el backend, US-5). La autoridad es el backend por petición: la
            campana no autoriza nada, solo presenta. */}
        {authenticated && <NotificationsBell />}
      </header>
      <main className="app-main">
        <Outlet />
      </main>
    </div>
  );
}
