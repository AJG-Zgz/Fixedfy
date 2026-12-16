import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import { LanguageSwitcher } from '../../../components/LanguageSwitcher';

/**
 * Ruta pública de confirmación post-borrado (spec 004 US-7, WEB-02). Vive FUERA
 * de `PasswordChangeGate`/`TwoFactorGate`/`AppLayout` — igual que `/login` y
 * `/change-password`, que son pantallas del propio ciclo de sesión — porque tras
 * el `204` ya no existe sesión ni identidad que mostrar: solo el aviso de cuenta
 * eliminada (nunca datos personales en pantalla, H-14).
 */
export const ACCOUNT_DELETED_PATH = '/account-deleted';

export function AccountDeletedPage() {
  const { t } = useTranslation();

  return (
    <div className="login-page">
      <header className="login-header">
        <span className="login-brand">{t('app.title')}</span>
        <LanguageSwitcher />
      </header>
      <main className="login-main">
        <section className="login-card" aria-labelledby="account-deleted-title">
          <h1 id="account-deleted-title">{t('privacy.deleted.title')}</h1>
          <p className="login-subtitle" role="status">
            {t('privacy.deleted.message')}
          </p>
          <Link to="/login" className="btn btn-primary">
            {t('privacy.deleted.loginAction')}
          </Link>
        </section>
      </main>
    </div>
  );
}
