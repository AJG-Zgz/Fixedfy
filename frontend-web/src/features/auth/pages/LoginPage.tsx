import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { LanguageSwitcher } from '../../../components/LanguageSwitcher';
import { useAuthStore } from '../auth-store';
import { LoginForm } from '../components/LoginForm';

/**
 * Página de acceso (spec 002, tarea 5.4; ampliada en T7 para el gate 003):
 * formulario + selector ES/EN en un layout propio (fuera de AppLayout).
 *
 * Con sesión ya autenticada redirige; y tras un login correcto navega a `/`, o a
 * `/change-password` si el backend reportó `password-change-required` (US-6/H6).
 * El destino se resuelve DESPUÉS de `login()` leyendo el store (el LoginForm no
 * conoce el router).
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
              // El login ya fijó el flag en el store: si queda pendiente, el
              // destino correcto es el gate, no la app.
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
