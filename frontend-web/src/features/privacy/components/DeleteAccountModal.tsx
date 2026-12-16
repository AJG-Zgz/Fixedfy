import { zodResolver } from '@hookform/resolvers/zod';
import { useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { ModalDialog } from '../../../components/ModalDialog';
import { toAuthApiError, type AuthApiError } from '../../auth/api/auth-errors';
import { PASSWORD_MAX_LENGTH } from '../../../lib/password-policy';
// Reutilización del validador local de factores de WEB-01 (mismo bounded
// context Identity): UX inmediata, no autoridad — el backend revalida.
import { isRecoveryCode, isTotp } from '../../auth/two-factor/lib/code-validation';
import { privacyApi } from '../api/privacy-api';
import { privacyDeleteErrorKey } from '../api/privacy-errors';

/**
 * Modal de borrado de cuenta RGPD (spec 004 US-7, WEB-02/T8): caso de uso
 * previsto del patrón `.modal--danger[data-confirm-step="1|2"]` de WEB-01.
 * Paso 1: advertencia de irreversibilidad (sin campos ni llamada). Paso 2:
 * confirmación fuerte con contraseña + código TOTP/recuperación OPCIONAL.
 *
 * Limitación MVP documentada: el contrato no expone lectura del estado 2FA (el
 * usuario lo ve en `/settings/security`), así que el campo de código siempre
 * aparece como opcional; si la cuenta tiene 2FA activo y se envía vacío, el
 * backend responde `400 TwoFactorCodeInvalid` y el error se muestra EN el campo
 * de código, guiando al usuario a introducir el factor.
 *
 * Mapeo de errores (BE-04): 401 `InvalidCredentials` → campo password;
 * 400 `TwoFactorCodeInvalid` → campo código; 422 `LastActiveAdmin` → banner
 * explicativo (transfiere el rol antes de borrarte; sin transferencia en MVP);
 * 429 → banner con `Retry-After` traducido (3/h).
 */
const deleteSchema = z.object({
  password: z
    .string()
    .min(1, { error: 'privacy.validation.passwordRequired' })
    .max(PASSWORD_MAX_LENGTH, { error: 'passwordPolicy.tooLong' }),
  code: z
    .string()
    .trim()
    .refine((value) => value === '' || isTotp(value) || isRecoveryCode(value), {
      error: 'privacy.validation.codeFormat',
    }),
});

type DeleteFormValues = z.infer<typeof deleteSchema>;

const DELETE_FIELDS = ['password', 'code'] as const;

interface ServerErrorFeedback {
  readonly messageKey: string;
  readonly retrySeconds: number | null;
}

interface DeleteAccountModalProps {
  readonly onClose: () => void;
  /** Tras el `204`: el padre cierra la sesión local y navega a `/account-deleted`. */
  readonly onDeleted: () => void;
}

export function DeleteAccountModal({ onClose, onDeleted }: DeleteAccountModalProps) {
  const { t } = useTranslation();
  const [step, setStep] = useState<1 | 2>(1);
  const [serverError, setServerError] = useState<ServerErrorFeedback | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    setFocus,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<DeleteFormValues>({
    resolver: zodResolver(deleteSchema),
    defaultValues: { password: '', code: '' },
  });

  const onSubmit = async (values: DeleteFormValues): Promise<void> => {
    setServerError(null);
    try {
      await privacyApi.deleteAccount(values.password, values.code === '' ? null : values.code);
      onDeleted();
    } catch (cause) {
      const error: AuthApiError = toAuthApiError(cause);
      if (error.code === 'InvalidCredentials') {
        setError('password', { message: privacyDeleteErrorKey(error.code) });
        setFocus('password');
        return;
      }
      if (error.code === 'TwoFactorCodeInvalid') {
        // Incluye el caso MVP: 2FA activo y campo vacío (sin lectura de estado).
        setError('code', { message: privacyDeleteErrorKey(error.code) });
        setFocus('code');
        return;
      }
      // 422 LastActiveAdmin / 400 ValidationFailed / 429 / red → banner con el
      // `Retry-After` traducido cuando lo haya.
      setServerError({
        messageKey: privacyDeleteErrorKey(error.code),
        retrySeconds: error.retryAfterSeconds,
      });
      alertRef.current?.focus();
    }
  };

  const onInvalid = (formErrors: FieldErrors<DeleteFormValues>): void => {
    const firstInvalid = DELETE_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const passwordError = errors.password?.message;
  const codeError = errors.code?.message;

  if (step === 1) {
    return (
      <ModalDialog
        titleId="delete-account-title"
        title={t('privacy.delete.modalTitle')}
        onClose={onClose}
        danger
        confirmStep={1}
        footer={
          <>
            <button type="button" className="btn btn-secondary" onClick={onClose}>
              {t('privacy.delete.cancel')}
            </button>
            <button
              type="button"
              className="btn btn-danger modal__confirm"
              onClick={() => {
                setStep(2);
              }}
            >
              {t('privacy.delete.continue')}
            </button>
          </>
        }
      >
        <div className="modal__body-text">
          <p>{t('privacy.delete.step1Intro')}</p>
          <div className="alert alert--warning">
            <p>{t('privacy.delete.step1Warning')}</p>
          </div>
        </div>
      </ModalDialog>
    );
  }

  return (
    <ModalDialog
      titleId="delete-account-title"
      title={t('privacy.delete.modalTitle')}
      onClose={onClose}
      danger
      confirmStep={2}
    >
      {serverError !== null && (
        <div className="alert alert--danger" role="alert" tabIndex={-1} ref={alertRef}>
          <p>{t(serverError.messageKey)}</p>
          {serverError.retrySeconds !== null && (
            <p className="alert__retry">{t('privacy.retryInSeconds', { seconds: serverError.retrySeconds })}</p>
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
          <label className="field__label" htmlFor="delete-account-password">
            {t('privacy.delete.passwordLabel')}
          </label>
          <input
            id="delete-account-password"
            className="input"
            type="password"
            autoComplete="current-password"
            aria-invalid={passwordError !== undefined}
            aria-describedby={passwordError !== undefined ? 'delete-account-password-error' : undefined}
            {...register('password')}
          />
          {passwordError !== undefined && (
            <p id="delete-account-password-error" className="field__error">
              {t(passwordError)}
            </p>
          )}
        </div>
        <div className="field">
          <label className="field__label" htmlFor="delete-account-code">
            {t('privacy.delete.codeLabel')}
          </label>
          <input
            id="delete-account-code"
            className="input input--otp"
            autoComplete="one-time-code"
            maxLength={11}
            aria-invalid={codeError !== undefined}
            aria-describedby={
              codeError !== undefined ? 'delete-account-code-error' : 'delete-account-code-hint'
            }
            {...register('code')}
          />
          <p id="delete-account-code-hint" className="field__hint">
            {t('privacy.delete.codeHint')}
          </p>
          {codeError !== undefined && (
            <p id="delete-account-code-error" className="field__error">
              {t(codeError)}
            </p>
          )}
        </div>
        <div className="modal__footer modal__footer--form">
          <button type="button" className="btn btn-secondary" onClick={onClose} disabled={isSubmitting}>
            {t('privacy.delete.cancel')}
          </button>
          <button
            type="submit"
            className="btn btn-danger modal__confirm"
            disabled={isSubmitting}
            aria-busy={isSubmitting}
          >
            {isSubmitting ? t('privacy.delete.working') : t('privacy.delete.confirm')}
          </button>
        </div>
      </form>
    </ModalDialog>
  );
}
