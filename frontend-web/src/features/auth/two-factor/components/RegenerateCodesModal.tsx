import { zodResolver } from '@hookform/resolvers/zod';
import { useRef } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { ModalDialog } from '../../../../components/ModalDialog';
import { toAuthApiError } from '../../api/auth-errors';
import { twoFactorApi } from '../api/two-factor-api';
import { twoFactorErrorKey } from '../api/two-factor-errors';
import { factorCodeSchema } from '../lib/code-validation';

/**
 * Modal de regeneración (spec 004 US-4): exige un segundo factor vigente (TOTP o
 * código de recuperación) y avisa de que el bloque anterior queda invalidado.
 * Al `200` el padre muestra el nuevo bloque UNA sola vez (RecoveryCodesPanel).
 * Peligro contenido → variante `.modal--danger` con paso de confirmación (D10).
 */
const regenerateSchema = z.object({
  code: factorCodeSchema('twoFactor.validation.codeRequired'),
});

type RegenerateFormValues = z.infer<typeof regenerateSchema>;

interface RegenerateCodesModalProps {
  readonly onClose: () => void;
  /** Códigos nuevos del `200`: el padre los muestra una sola vez. */
  readonly onRegenerated: (codes: readonly string[]) => void;
}

export function RegenerateCodesModal({ onClose, onRegenerated }: RegenerateCodesModalProps) {
  const { t } = useTranslation();
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    setFocus,
    reset,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<RegenerateFormValues>({
    resolver: zodResolver(regenerateSchema),
    defaultValues: { code: '' },
  });

  const onSubmit = async (values: RegenerateFormValues): Promise<void> => {
    try {
      const result = await twoFactorApi.regenerateRecoveryCodes(values.code);
      onRegenerated(result.recoveryCodes);
    } catch (cause) {
      const error = toAuthApiError(cause);
      if (error.code === 'TwoFactorCodeInvalid' || error.code === 'ValidationFailed') {
        // `reset` primero: después de setError borraria el mensaje.
        reset({ code: '' });
        setError('code', { message: twoFactorErrorKey(error.code) });
        setFocus('code');
        return;
      }
      alertRef.current?.focus();
      // Errores no corregibles en el campo (409/429/401…): banner del modal.
      setError('root', { message: twoFactorErrorKey(error.code) });
    }
  };

  const onInvalid = (formErrors: FieldErrors<RegenerateFormValues>): void => {
    if (formErrors.code !== undefined) {
      setFocus('code');
    }
  };

  const codeError = errors.code?.message;
  const rootError = errors.root?.message;

  return (
    <ModalDialog
      titleId="regenerate-codes-title"
      title={t('twoFactor.regenerate.title')}
      onClose={onClose}
      danger
      confirmStep={2}
    >
      <div className="modal__body-text">
        <p>{t('twoFactor.regenerate.intro')}</p>
        <div className="alert alert--warning">
          <p>{t('twoFactor.regenerate.warning')}</p>
        </div>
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
            <label className="field__label" htmlFor="regenerate-code">
              {t('twoFactor.regenerate.codeLabel')}
            </label>
            <input
              id="regenerate-code"
              className="input input--otp"
              autoComplete="one-time-code"
              maxLength={11}
              aria-invalid={codeError !== undefined}
              aria-describedby={codeError !== undefined ? 'regenerate-code-error' : undefined}
              {...register('code')}
            />
            {codeError !== undefined && (
              <p id="regenerate-code-error" className="field__error">
                {t(codeError)}
              </p>
            )}
          </div>
          <div className="modal__footer modal__footer--form">
            <button type="button" className="btn btn-secondary" onClick={onClose} disabled={isSubmitting}>
              {t('twoFactor.regenerate.cancel')}
            </button>
            <button
              type="submit"
              className="btn btn-danger modal__confirm"
              disabled={isSubmitting}
              aria-busy={isSubmitting}
            >
              {isSubmitting ? t('twoFactor.regenerate.working') : t('twoFactor.regenerate.confirm')}
            </button>
          </div>
        </form>
      </div>
    </ModalDialog>
  );
}
