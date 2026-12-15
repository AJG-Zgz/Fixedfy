import { useTranslation } from 'react-i18next';

/**
 * Tarjeta de exportación RGPD (`GET me/export`, spec 004 US-7). Componente de
 * presentación: el estado (spinner, feedback traducido) lo posee la página; la
 * acción se dispara con `onExport`. El botón refleja `aria-busy` mientras se
 * prepara la descarga (patrón D10 de WEB-00/WEB-01).
 */
interface DataExportCardProps {
  readonly exporting: boolean;
  readonly onExport: () => void;
}

export function DataExportCard({ exporting, onExport }: DataExportCardProps) {
  const { t } = useTranslation();

  return (
    <section className="card" aria-labelledby="privacy-export-title">
      <header className="card__header">
        <h3 className="card__title" id="privacy-export-title">
          {t('privacy.export.title')}
        </h3>
      </header>
      <div className="card__body">
        <p>{t('privacy.export.intro')}</p>
        <p className="field__hint">{t('privacy.export.privacyNote')}</p>
      </div>
      <footer className="card__footer">
        <button
          type="button"
          className="btn btn-primary"
          disabled={exporting}
          aria-busy={exporting}
          onClick={onExport}
        >
          {exporting ? t('privacy.export.working') : t('privacy.export.action')}
        </button>
      </footer>
    </section>
  );
}
