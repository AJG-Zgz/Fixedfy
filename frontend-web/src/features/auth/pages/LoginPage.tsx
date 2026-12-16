import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { LanguageSwitcher } from '../../../components/LanguageSwitcher';
import { useAuthStore } from '../auth-store';
import { LoginForm } from '../components/LoginForm';

/**
 * Página de acceso (spec 002, tarea 5.4; ampliada en T7 para el gate 003 y en
 * WEB-01/004 para el login en dos pasos): formulario + selector ES/EN en un
 * layout propio (fuera de AppLayout).
 *
 * Con sesión ya autenticada redirige; y tras un login correcto navega a `/`, a
 * `/change-password` si el backend reportó `password-change-required` (US-6/H6),
 * o a `/login/2fa` si el login emitió desafío de segundo factor (US-2 de 004:
 * 200 sin tokens, `two-factor-token` solo en memoria del store). El destino se
 * resuelve DESPUÉS de `login()` leyendo el store (el LoginForm no conoce el
 * router).
 */
export function LoginPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const status = useAuthStore((state) => state.status);
  const passwordChangeRequired = useAuthStore((state) => state.passwordChangeRequired);

  if (status === 'authenticated') {
    return <Navigate to={passwordChangeRequired ? '/change-password' : '/'} replace />;
  }

  return (
    <div className="login-page">
      <header className="login-header">
        <span className="login-brand">{t('app.title')}</span>
        <LanguageSwitcher />
      </header>
      <main className="login-main">
        <section className="login-card" aria-labelledby="login-title">
          <h1 id="login-title">{t('auth.title')}</h1>
          <p className="login-subtitle">{t('auth.subtitle')}</p>
          <LoginForm
            onSuccess={() => {
              // El login ya fijó el estado en el store: con desafío pendiente no
              // hay sesión todavía, el destino es el challenge (US-2). Si además
              // queda contraseña pendiente tras verificar, la página de challenge
              // lo respeta al completar.
              if (useAuthStore.getState().twoFactorChallenge !== null) {
                navigate('/login/2fa', { replace: true });
                return;
              }
              const target = useAuthStore.getState().passwordChangeRequired
                ? '/change-password'
                : '/';
              navigate(target, { replace: true });
            }}
          />
        </section>
      </main>
    </div>
  );
}
