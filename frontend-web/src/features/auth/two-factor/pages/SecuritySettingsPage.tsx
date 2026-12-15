import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate } from 'react-router-dom';
import { toAuthApiError } from '../../api/auth-errors';
import { useAuthStore } from '../../auth-store';
import { DisableTwoFactorModal } from '../components/DisableTwoFactorModal';
import { FeedbackAlert, type ActionFeedback } from '../components/FeedbackAlert';
import { RecoveryCodesPanel } from '../components/RecoveryCodesPanel';
import { RegenerateCodesModal } from '../components/RegenerateCodesModal';
import { TwoFactorSetupCard } from '../components/TwoFactorSetupCard';
import { twoFactorApi, type TwoFactorSetupResult } from '../api/two-factor-api';
import { twoFactorErrorKey } from '../api/two-factor-errors';

/**
 * Página `/settings/security` (spec 004 US-1/US-4/US-5): estado del 2FA y
 * gestión completa — activar (QR + secreto + TOTP, códigos de recuperación una
 * sola vez), regenerar el bloque y desactivar (password + factor).
 *
 * Estado 2FA: sin endpoint de lectura en el contrato MVP, la UI parte del
 * último estado OBSERVADO en memoria (`auth-store.twoFactorEnabled`) y el botón
 * «Activar» sondea el backend: un `409 TwoFactorAlreadyEnabled` alinea el
 * estado sin exponer secretos. La autoridad sigue siendo la BD por petición
 * (gate `403 TwoFactorRequired`); el badge es informativo.
 *
 * Privacidad (H-14): `secret`, `otpauth-uri` y `recovery-codes` viven solo en
 * memoria de este árbol de componentes; al cerrar el panel de códigos o la
 * pestaña desaparecen (contrato: se muestran UNA vez).
 */

type RecoverySource = 'activate' | 'regenerate';

export function SecuritySettingsPage() {
  const { t } = useTranslation();
  const status = useAuthStore((state) => state.status);
  const twoFactorEnabled = useAuthStore((state) => state.twoFactorEnabled);
  const twoFactorRequired = useAuthStore((state) => state.twoFactorRequired);
  const completeTwoFactorSetup = useAuthStore((state) => state.completeTwoFactorSetup);
  const setTwoFactorEnabled = useAuthStore((state) => state.setTwoFactorEnabled);

  const [enrollment, setEnrollment] = useState<TwoFactorSetupResult | null>(null);
  const [recovery, setRecovery] = useState<{ codes: readonly string[]; source: RecoverySource } | null>(
    null,
  );
  const [modal, setModal] = useState<'regenerate' | 'disable' | null>(null);
  const [feedback, setFeedback] = useState<ActionFeedback | null>(null);
  const [starting, setStarting] = useState(false);
  const feedbackRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (feedback !== null) {
      feedbackRef.current?.focus();
    }
  }, [feedback]);

  const handleStartSetup = useCallback(async (): Promise<void> => {
    setStarting(true);
    setFeedback(null);
    try {
      const result = await twoFactorApi.setup();
      setEnrollment(result);
    } catch (cause) {
      const error = toAuthApiError(cause);
      if (error.code === 'TwoFactorAlreadyEnabled') {
        // Sondeo revelador (sin endpoint de estado): alinear y ofrecer gestión.
        setTwoFactorEnabled(true);
        setFeedback({ kind: 'success', messageKey: 'twoFactor.settings.alreadyEnabled', retrySeconds: null, info: true });
      } else {
        setFeedback({
          kind: 'error',
          messageKey: twoFactorErrorKey(error.code),
          retrySeconds: error.retryAfterSeconds,
        });
      }
    } finally {
      setStarting(false);
    }
  }, [setTwoFactorEnabled]);

  const handleActivated = useCallback(
    (codes: readonly string[]): void => {
      setEnrollment(null);
      setRecovery({ codes, source: 'activate' });
      // 200 de activate: el backend ya exige 2FA; libera el gate del admin (US-3).
      completeTwoFactorSetup();
    },
    [completeTwoFactorSetup],
  );

  const handleRecoveryDone = useCallback((): void => {
    const source = recovery?.source;
    setRecovery(null); // irreversible en UI: los códigos dejan de existir en memoria.
    if (source === 'activate') {
      setFeedback({ kind: 'success', messageKey: 'twoFactor.settings.activated', retrySeconds: null });
    } else if (source === 'regenerate') {
      setFeedback({ kind: 'success', messageKey: 'twoFactor.settings.regenerated', retrySeconds: null });
    }
  }, [recovery]);

  const handleRegenerated = useCallback((codes: readonly string[]): void => {
    setModal(null);
    setFeedback(null);
    setRecovery({ codes, source: 'regenerate' });
  }, []);

  const handleDisabled = useCallback((): void => {
    setModal(null);
    setEnrollment(null);
    setRecovery(null);
    setTwoFactorEnabled(false);
    setFeedback({ kind: 'success', messageKey: 'twoFactor.settings.disabledDone', retrySeconds: null });
  }, [setTwoFactorEnabled]);

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }

  return (
    <section className="settings-security" aria-labelledby="settings-security-title">
      <h2 id="settings-security-title">{t('twoFactor.settings.title')}</h2>
      <p className="users-subtitle">{t('twoFactor.settings.subtitle')}</p>

      {twoFactorRequired && (
        <div className="callout" role="alert">
          <p>{t('twoFactor.gate.message')}</p>
        </div>
      )}

      <FeedbackAlert ref={feedbackRef} feedback={feedback} />

      <section className="card" aria-labelledby="two-factor-state-title">
        <header className="card__header">
          <h3 className="card__title" id="two-factor-state-title">
            {t('twoFactor.settings.stateLabel')}
          </h3>
          <span className={twoFactorEnabled ? 'badge badge--success' : 'badge badge--neutral'}>
            {twoFactorEnabled ? t('twoFactor.settings.enabled') : t('twoFactor.settings.disabled')}
          </span>
        </header>
        <div className="card__body">
          <p>{twoFactorEnabled ? t('twoFactor.settings.enabledNote') : t('twoFactor.settings.disabledNote')}</p>
          {twoFactorEnabled && <p className="field__hint">{t('twoFactor.settings.lossWarning')}</p>}
        </div>
        <footer className="card__footer">
          {!twoFactorEnabled && (
            <button
              type="button"
              className="btn btn-primary"
              disabled={starting || enrollment !== null}
              aria-busy={starting}
              onClick={() => void handleStartSetup()}
            >
              {starting ? t('twoFactor.settings.enabling') : t('twoFactor.settings.enableAction')}
            </button>
          )}
          {twoFactorEnabled && (
            <>
              <button
                type="button"
                className="btn btn-secondary"
                onClick={() => {
                  setFeedback(null);
                  setModal('regenerate');
                }}
              >
                {t('twoFactor.settings.regenerateAction')}
              </button>
              <button
                type="button"
                className="btn btn-danger"
                onClick={() => {
                  setFeedback(null);
                  setModal('disable');
                }}
              >
                {t('twoFactor.settings.disableAction')}
              </button>
            </>
          )}
        </footer>
      </section>

      {enrollment !== null && recovery === null && (
        <TwoFactorSetupCard
          enrollment={enrollment}
          onActivated={handleActivated}
          onCancel={() => {
            // Descarta el enrolamiento EN PANTALLA (el pendiente expira solo en BD).
            setEnrollment(null);
            setFeedback({ kind: 'success', messageKey: 'twoFactor.settings.setupCancelled', retrySeconds: null, info: true });
          }}
        />
      )}

      {recovery !== null && <RecoveryCodesPanel codes={recovery.codes} onDone={handleRecoveryDone} />}

      {modal === 'regenerate' && (
        <RegenerateCodesModal
          onClose={() => {
            setModal(null);
          }}
          onRegenerated={handleRegenerated}
        />
      )}
      {modal === 'disable' && (
        <DisableTwoFactorModal
          onClose={() => {
            setModal(null);
          }}
          onDisabled={handleDisabled}
        />
      )}
    </section>
  );
}
