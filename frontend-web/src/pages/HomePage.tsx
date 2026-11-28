import { useTranslation } from 'react-i18next';

/**
 * Pantalla inicial informativa (T7.1): sin lógica de negocio (spec 001 no la
 * incluye). Muestra el vocabulario de salud de plataforma traducido en el
 * idioma activo — las keys health.status.* de specs/001 §7 — y un marcador de
 * carga para dejar visible el estado `common.loading` del i18n.
 */
export function HomePage() {
  const { t } = useTranslation();
  return (
    <section className="home-page">
      <p className="skeleton-note" data-testid="loading-note">
        {t('common.loading')}
      </p>
      <ul className="status-legend">
        <li data-status="healthy">
          <span className="status-dot status-dot--healthy" aria-hidden="true" />
          {t('health.status.healthy')}
        </li>
        <li data-status="degraded">
          <span className="status-dot status-dot--degraded" aria-hidden="true" />
          {t('health.status.degraded')}
        </li>
      </ul>
    </section>
  );
}
