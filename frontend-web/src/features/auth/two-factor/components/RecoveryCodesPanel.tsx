import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { copyTextToClipboard } from '../lib/clipboard';

/**
 * Bloque de códigos de recuperación mostrado UNA sola vez (spec 004 US-1/US-4).
 * La irreversibilidad es de UI y de contrato: cuando el usuario marca «los he
 * guardado» y cierra, el panel se desmonta y las claves solo vivían en memoria
 * del componente — no hay forma de volver a verlas (el servidor guarda hashes).
 * Incluye la advertencia de pérdida de acceso del MVP (sin dispositivo y sin
 * códigos = bloqueado, hay que contactar a soporte).
 */
interface RecoveryCodesPanelProps {
  readonly codes: readonly string[];
  /** Se invoca al cerrar tras confirmar la guarda (el padre descarta los códigos). */
  readonly onDone: () => void;
}

export function RecoveryCodesPanel({ codes, onDone }: RecoveryCodesPanelProps) {
  const { t } = useTranslation();
  const [saved, setSaved] = useState(false);
  const [copyState, setCopyState] = useState<'idle' | 'copied' | 'unavailable'>('idle');

  const handleCopy = async (): Promise<void> => {
    // Los códigos se copian SOLO a petición explícita del usuario; nunca se
    // escriben en cachés persistentes ni se registran (H-14).
    const ok = await copyTextToClipboard(codes.join('\n'));
    setCopyState(ok ? 'copied' : 'unavailable');
  };

  return (
    <section className="card two-factor-recovery" aria-labelledby="recovery-codes-title">
      <header className="card__header">
        <h3 className="card__title" id="recovery-codes-title">
          {t('twoFactor.recovery.title')}
        </h3>
      </header>
      <div className="card__body">
        <div className="alert alert--warning" role="alert">
          <p>{t('twoFactor.recovery.intro')}</p>
          <p>{t('twoFactor.recovery.warning')}</p>
        </div>
        <ul className="recovery-codes" aria-label={t('twoFactor.recovery.listLabel')}>
          {codes.map((code) => (
            <li key={code} className="recovery-codes__item">
              <code className="recovery-codes__value">{code}</code>
            </li>
          ))}
        </ul>
        <div className="two-factor-recovery__actions">
          <button type="button" className="btn btn-secondary btn--sm" onClick={() => void handleCopy()}>
            {t('twoFactor.recovery.copy')}
          </button>
          {copyState === 'copied' && <p role="status">{t('twoFactor.recovery.copied')}</p>}
          {copyState === 'unavailable' && (
            <p role="status">{t('twoFactor.recovery.copyUnavailable')}</p>
          )}
        </div>
        <div className="field">
          <label className="field__label" htmlFor="recovery-saved">
            <input
              id="recovery-saved"
              type="checkbox"
              checked={saved}
              onChange={(event) => {
                setSaved(event.target.checked);
              }}
            />
            {t('twoFactor.recovery.savedCheckbox')}
          </label>
        </div>
      </div>
      <footer className="card__footer">
        <button
          type="button"
          className="btn btn-primary"
          disabled={!saved}
          onClick={onDone}
        >
          {t('twoFactor.recovery.close')}
        </button>
      </footer>
    </section>
  );
}
