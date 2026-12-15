import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { toAuthApiError, type AuthApiError } from '../../api/auth-errors';
import { twoFactorApi } from '../api/two-factor-api';
import { twoFactorErrorKey } from '../api/two-factor-errors';
import { renderOtpauthQr } from '../lib/qr';
import { totpSchema } from '../lib/code-validation';
import { copyTextToClipboard } from '../lib/clipboard';

/**
 * Paso 1–2 del enrolamiento (spec 004 US-1): QR del `otpauth-uri` renderizado en
 * cliente (`qrcode`, D9) + secreto Base32 copiable + formulario de activación con
 * TOTP de 6 dígitos. El secreto y la URI viven SOLO en memoria de este
 * componente mientras el enrolamiento está en pantalla: nunca Web Storage ni
 * cachés de React Query (H-14).
 */
const activateSchema = z.object({
  code: totpSchema('twoFactor.validation.totpRequired'),
});

type ActivateFormValues = z.infer<typeof activateSchema>;

interface TwoFactorSetupCardProps {
  readonly enrollment: { readonly secret: string; readonly otpauthUri: string };
  /** Tras `activate` OK: el padre muestra los códigos y libera el gate. */
  readonly onActivated: (codes: readonly string[]) => void;
  /** Descarta el enrolamiento EN PANTALLA (el pendiente expira solo en BD). */
  readonly onCancel: () => void;
}

export function TwoFactorSetupCard({ enrollment, onActivated, onCancel }: TwoFactorSetupCardProps) {
  const { t } = useTranslation();
  const [qrDataUrl, setQrDataUrl] = useState<string | null>(null);
  const [qrFailed, setQrFailed] = useState(false);
  const [secretCopied, setSecretCopied] = useState(false);
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    setFocus,
    reset,
    formState: { errors, isSubmitting },
  } = useForm<ActivateFormValues>({
    resolver: zodResolver(activateSchema),
    defaultValues: { code: '' },
  });

  useEffect(() => {
    let active = true;
    setQrDataUrl(null);
    setQrFailed(false);
    void renderOtpauthQr(enrollment.otpauthUri)
      .then((dataUrl) => {
        if (active) {
          setQrDataUrl(dataUrl);
        }
      })
      .catch(() => {
        // Sin QR (entorno sin canvas, URI rara): queda la clave manual (US-1).
        if (active) {
          setQrFailed(true);
        }
      });
    return () => {
      active = false;
    };
  }, [enrollment.otpauthUri]);

  useEffect(() => {
    if (serverError !== null) {
      alertRef.current?.focus();
    }
  }, [serverError]);

  const onSubmit = async (values: ActivateFormValues): Promise<void> => {
    setServerError(null);
    try {
      const result = await twoFactorApi.activate(values.code);
      // El padre elimina `enrollment` de memoria al mostrar los códigos.
      onActivated(result.recoveryCodes);
    } catch (cause) {
      const error = toAuthApiError(cause);
      setServerError(error);
      if (error.code === 'TwoFactorCodeInvalid' || error.code === 'ValidationFailed') {
        // Reintentable: campo limpio para el próximo TOTP vigente.
        reset({ code: '' });
        setFocus('code');
      }
    }
  };

  const onInvalid = (formErrors: FieldErrors<ActivateFormValues>): void => {
    if (formErrors.code !== undefined) {
      setFocus('code');
    }
  };

  const codeError = errors.code?.message;

  const copySecret = async (): Promise<void> => {
    // Escritura bajo petición explícita; el secreto no toca persistencia (H-14).
    setSecretCopied(await copyTextToClipboard(enrollment.secret));
  };

  return (
    <section className="card two-factor-setup" aria-labelledby="two-factor-setup-title">
      <header className="card__header">
        <h3 className="card__title" id="two-factor-setup-title">
          {t('twoFactor.setup.title')}
        </h3>
      </header>
      <div className="card__body">
        <p>{t('twoFactor.setup.intro')}</p>
        <div className="two-factor-setup__qr">
          {qrDataUrl !== null && (
            <img className="two-factor-setup__qr-image" src={qrDataUrl} alt={t('twoFactor.setup.qrAlt')} />
          )}
          {qrDataUrl === null && !qrFailed && (
            <p className="loading-state" role="status">
              {t('common.loading')}
            </p>
          )}
          {qrFailed && <p className="alert alert--warning">{t('twoFactor.setup.qrFailed')}</p>}
        </div>
        <div className="field">
          <span className="field__label" id="two-factor-secret-label">
            {t('twoFactor.setup.secretLabel')}
          </span>
          <code className="two-factor-setup__secret" aria-labelledby="two-factor-secret-label">
            {enrollment.secret}
          </code>
          <button type="button" className="btn btn-secondary btn--sm" onClick={() => void copySecret()}>
            {t('twoFactor.setup.copySecret')}
          </button>
          {secretCopied && <p role="status">{t('twoFactor.setup.secretCopied')}</p>}
        </div>

        <h4 className="two-factor-setup__step2">{t('twoFactor.setup.step2Title')}</h4>
        {serverError !== null && (
          <div className="alert alert--danger" role="alert" tabIndex={-1} ref={alertRef}>
            <p>{t(twoFactorErrorKey(serverError.code))}</p>
            {serverError.retryAfterSeconds !== null && (
              <p className="alert__retry">
                {t('twoFactor.retryInSeconds', { seconds: serverError.retryAfterSeconds })}
              </p>
            )}
          </div>
        )}
        <form
          className="two-factor-form"
          noValidate
          onSubmit={(event) => {
            void handleSubmit(onSubmit, onInvalid)(event);
          }}
        >
          <div className="field">
            <label className="field__label" htmlFor="two-factor-activate-code">
              {t('twoFactor.setup.codeLabel')}
            </label>
            <input
              id="two-factor-activate-code"
              className="input input--otp"
              inputMode="numeric"
              autoComplete="one-time-code"
              maxLength={6}
              aria-invalid={codeError !== undefined}
              aria-describedby={codeError !== undefined ? 'two-factor-activate-code-error' : undefined}
              {...register('code')}
            />
            {codeError !== undefined && (
              <p id="two-factor-activate-code-error" className="field__error">
                {t(codeError)}
              </p>
            )}
          </div>
          <div className="card__footer">
            <button type="button" className="btn btn-secondary" onClick={onCancel}>
              {t('twoFactor.setup.cancel')}
            </button>
            <button type="submit" className="btn btn-primary" disabled={isSubmitting} aria-busy={isSubmitting}>
              {isSubmitting ? t('twoFactor.setup.activating') : t('twoFactor.setup.activate')}
            </button>
          </div>
        </form>
      </div>
    </section>
  );
}
