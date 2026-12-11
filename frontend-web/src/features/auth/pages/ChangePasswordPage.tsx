import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { LanguageSwitcher } from '../../../components/LanguageSwitcher';
import { useAuthStore } from '../auth-store';
import { ChangePasswordForm } from '../components/ChangePasswordForm';

/**
 * Página de cambio de contraseña OBLIGATORIO (spec 003 US-6, tarea T7).
 *
 * El gate (`PasswordChangeGate`) redirige aquí mientras `passwordChangeRequired`
 * sea `true` y bloquea el resto de la app. Fuera del gate:
 *  - sin sesión ⇒ `/login`;
 *  - sesión sin cambio pendiente ⇒ `/` (no hay flujo de cambio voluntario en 003).
 * Tras el `204` del formulario, el store libera el gate y se navega a `/`.
 */
export function ChangePasswordPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const status = useAuthStore((state) => state.status);
  const passwordChangeRequired = useAuthStore((state) => state.passwordChangeRequired);

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }
  if (!passwordChangeRequired) {
    return <Navigate to="/" replace />;
  }

  return (
    <div className="login-page">
      <header className="login-header">
        <span className="login-brand">{t('app.title')}</span>
        <LanguageSwitcher />
      </header>
      <main className="login-main">
        <section className="login-card" aria-labelledby="change-password-title">
          <h1 id="change-password-title">{t('changePassword.title')}</h1>
          <p className="login-subtitle">{t('changePassword.subtitle')}</p>
          <ChangePasswordForm
            onSuccess={() => {
              navigate('/', { replace: true });
            }}
          />
        </section>
      </main>
    </div>
  );
}
