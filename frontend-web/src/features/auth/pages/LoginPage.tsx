import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { LanguageSwitcher } from '../../../components/LanguageSwitcher';
import { useAuthStore } from '../auth-store';
import { LoginForm } from '../components/LoginForm';

/**
 * Página de acceso (spec 002, tarea 5.4): formulario + selector ES/EN en un
 * layout propio (fuera de AppLayout). Si la sesión ya está autenticada, redirige
 * a la pantalla inicial; tras un login correcto navega a `/`.
 */
export function LoginPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const status = useAuthStore((state) => state.status);

  if (status === 'authenticated') {
    return <Navigate to="/" replace />;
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
              navigate('/', { replace: true });
            }}
          />
        </section>
      </main>
    </div>
  );
}
