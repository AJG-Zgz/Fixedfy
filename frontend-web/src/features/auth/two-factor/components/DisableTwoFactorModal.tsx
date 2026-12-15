import { zodResolver } from '@hookform/resolvers/zod';
import { useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { ModalDialog } from '../../../../components/ModalDialog';
import { toAuthApiError, type AuthApiError } from '../../api/auth-errors';
import { twoFactorApi } from '../api/two-factor-api';
import { twoFactorErrorKey } from '../api/two-factor-errors';
import { factorCodeSchema } from '../lib/code-validation';
import { PASSWORD_MAX_LENGTH } from '../../../../lib/password-policy';

/**
 * Modal de desactivación de 2FA (spec 004 US-5): doble confirmación con el patrón
 * `.modal--danger[data-confirm-step="1|2"]` (WEB-00/D10, reutilizable en T8) y
 * verificación fuerte en el paso 2: password + segundo factor (TOTP o código de
 * recuperación). El `409 TwoFactorMandatory` del TenantAdmin activo se explica con
 * un mensaje propio (regla de dominio: el admin no puede desactivar 2FA).
 */
const disableSchema = z.object({
  password: z.string().min(1, { error: 'twoFactor.validation.passwordRequired' }).max(PASSWORD_MAX_LENGTH, {
    error: 'passwordPolicy.tooLong',
  }),
  code: factorCodeSchema('twoFactor.validation.codeRequired'),
});

type DisableFormValues = z.infer<typeof disableSchema>;

const DISABLE_FIELDS = ['password', 'code'] as const;

interface DisableTwoFactorModalProps {
  readonly onClose: () => void;
  /** Tras `204`: el padre marca 2FA desactivada e informa. */
  readonly onDisabled: () => void;
}

export function DisableTwoFactorModal({ onClose, onDisabled }: DisableTwoFactorModalProps) {
  const { t } = useTranslation();
  const [step, setStep] = useState<1 | 2>(1);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    setFocus,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<DisableFormValues>({
    resolver: zodResolver(disableSchema),
    defaultValues: { password: '', code: '' },
  });

  const onSubmit = async (values: DisableFormValues): Promise<void> => {
    try {
      await twoFactorApi.disable(values.password, values.code);
      onDisabled();
    } catch (cause) {
      const error: AuthApiError = toAuthApiError(cause);
      if (error.code === 'InvalidCredentials') {
        setError('password', { message: twoFactorErrorKey(error.code) });
        setFocus('password');
        return;
      }
      if (error.code === 'TwoFactorCodeInvalid' || error.code === 'ValidationFailed') {
        setError('code', { message: twoFactorErrorKey(error.code) });
        setFocus('code');
        return;
      }
      // 409 TwoFactorMandatory / 409 NotEnabled / 429 / red → banner explicativo.
      setError('root', { message: twoFactorErrorKey(error.code) });
      alertRef.current?.focus();
    }
  };

  const onInvalid = (formErrors: FieldErrors<DisableFormValues>): void => {
    const firstInvalid = DISABLE_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const passwordError = errors.password?.message;
  const codeError = errors.code?.message;
  const rootError = errors.root?.message;

  if (step === 1) {
    return (
      <ModalDialog
        titleId="disable-2fa-title"
        title={t('twoFactor.disable.title')}
        onClose={onClose}
        danger
        confirmStep={1}
        footer={
          <>
            <button type="button" className="btn btn-secondary" onClick={onClose}>
              {t('twoFactor.disable.cancel')}
            </button>
            <button
              type="button"
              className="btn btn-danger modal__confirm"
              onClick={() => {
                setStep(2);
              }}
            >
              {t('twoFactor.disable.continue')}
            </button>
          </>
        }
      >
        <p>{t('twoFactor.disable.intro')}</p>
        <div className="alert alert--warning">
          <p>{t('twoFactor.disable.warning')}</p>
        </div>
      </ModalDialog>
    );
  }

  return (
    <ModalDialog
      titleId="disable-2fa-title"
      title={t('twoFactor.disable.title')}
      onClose={onClose}
      danger
      confirmStep={2}
    >
      {rootError !== undefined && (
        <div className="alert alert--danger" role="alert" tabIndex={-1} ref={alertRef}>
          <p>{t(rootError)}</p>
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
          <label className="field__label" htmlFor="disable-password">
            {t('twoFactor.disable.passwordLabel')}
          </label>
          <input
            id="disable-password"
            className="input"
            type="password"
            autoComplete="current-password"
            aria-invalid={passwordError !== undefined}
            aria-describedby={passwordError !== undefined ? 'disable-password-error' : undefined}
            {...register('password')}
          />
          {passwordError !== undefined && (
            <p id="disable-password-error" className="field__error">
              {t(passwordError)}
            </p>
          )}
        </div>
        <div className="field">
          <label className="field__label" htmlFor="disable-code">
            {t('twoFactor.disable.codeLabel')}
          </label>
          <input
            id="disable-code"
            className="input input--otp"
            autoComplete="one-time-code"
            maxLength={11}
            aria-invalid={codeError !== undefined}
            aria-describedby={codeError !== undefined ? 'disable-code-error' : undefined}
            {...register('code')}
          />
          {codeError !== undefined && (
            <p id="disable-code-error" className="field__error">
              {t(codeError)}
            </p>
          )}
        </div>
        <div className="modal__footer modal__footer--form">
          <button type="button" className="btn btn-secondary" onClick={onClose} disabled={isSubmitting}>
            {t('twoFactor.disable.cancel')}
          </button>
          <button
            type="submit"
            className="btn btn-danger modal__confirm"
            disabled={isSubmitting}
            aria-busy={isSubmitting}
          >
            {isSubmitting ? t('twoFactor.disable.working') : t('twoFactor.disable.confirm')}
          </button>
        </div>
      </form>
    </ModalDialog>
  );
}
