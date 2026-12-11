import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import {
  PASSWORD_MAX_LENGTH,
  PASSWORD_POLICY_HINT_KEY,
  passwordPolicySchema,
} from '../../../lib/password-policy';
import { authApi } from '../api/auth-api';
import { AuthApiError, toAuthApiError } from '../api/auth-errors';
import { changePasswordErrorKey } from '../api/change-password-errors';
import { useAuthStore } from '../auth-store';

const changePasswordSchema = z.object({
  currentPassword: z
    .string()
    .min(1, { error: 'changePassword.validation.currentRequired' })
    .max(PASSWORD_MAX_LENGTH, { error: 'passwordPolicy.tooLong' }),
  newPassword: passwordPolicySchema('changePassword.validation.newRequired'),
});

type ChangePasswordFormValues = z.infer<typeof changePasswordSchema>;

const CHANGE_PASSWORD_FIELDS = ['currentPassword', 'newPassword'] as const;

interface ChangePasswordFormProps {
  /** Se invoca SOLO tras `204` (gate liberado); la página navega a `/`. */
  readonly onSuccess: () => void;
}

/**
 * Formulario de cambio de contraseña OBLIGATORIO (spec 003 US-6, tarea T7):
 * espejo local de la política del VO `Password` (UX, no autoridad) + errores
 * ProblemDetails traducidos (`401 InvalidCredentials`, `429` con
 * `Retry-After`…). Accesible: labels, `aria-invalid`/`aria-describedby` y foco
 * en el error. No acepta ni muestra la identidad: el backend usa solo el
 * access token.
 */
export function ChangePasswordForm({ onSuccess }: ChangePasswordFormProps) {
  const { t } = useTranslation();
  const completePasswordChange = useAuthStore((state) => state.completePasswordChange);
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    setFocus,
    formState: { errors, isSubmitting },
  } = useForm<ChangePasswordFormValues>({
    resolver: zodResolver(changePasswordSchema),
    defaultValues: { currentPassword: '', newPassword: '' },
  });

  useEffect(() => {
    if (serverError !== null) {
      alertRef.current?.focus();
    }
  }, [serverError]);

  const onSubmit = async (values: ChangePasswordFormValues): Promise<void> => {
    setServerError(null);
    try {
      await authApi.changeOwnPassword(values.currentPassword, values.newPassword);
      // 204: el backend limpia el flag y activa la membership; el store libera
      // el gate y la app queda navegable.
      completePasswordChange();
      onSuccess();
    } catch (cause) {
      setServerError(toAuthApiError(cause));
    }
  };

  const onInvalid = (formErrors: FieldErrors<ChangePasswordFormValues>): void => {
    const firstInvalid = CHANGE_PASSWORD_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const currentError = errors.currentPassword?.message;
  const newError = errors.newPassword?.message;

  return (
    <form
      className="change-password-form"
      noValidate
      onSubmit={(event) => {
        void handleSubmit(onSubmit, onInvalid)(event);
      }}
    >
      {serverError !== null && (
        <div className="form-alert" role="alert" tabIndex={-1} ref={alertRef}>
          <p>{t(changePasswordErrorKey(serverError.code))}</p>
          {serverError.retryAfterSeconds !== null && (
            <p className="form-alert__retry">
              {t('changePassword.retryInSeconds', { seconds: serverError.retryAfterSeconds })}
            </p>
          )}
        </div>
      )}

      <div className="form-field">
        <label htmlFor="change-current-password">{t('changePassword.currentPassword')}</label>
        <input
          id="change-current-password"
          type="password"
          autoComplete="current-password"
          aria-invalid={currentError !== undefined}
          aria-describedby={currentError !== undefined ? 'change-current-password-error' : undefined}
          {...register('currentPassword')}
        />
        {currentError !== undefined && (
          <p id="change-current-password-error" className="field-error">
            {t(currentError)}
          </p>
        )}
      </div>

      <div className="form-field">
        <label htmlFor="change-new-password">{t('changePassword.newPassword')}</label>
        <input
          id="change-new-password"
          type="password"
          autoComplete="new-password"
          aria-invalid={newError !== undefined}
          aria-describedby={newError !== undefined ? 'change-new-password-error' : undefined}
          {...register('newPassword')}
        />
        {newError !== undefined && (
          <p id="change-new-password-error" className="field-error">
            {t(newError)}
          </p>
        )}
        <p className="form-hint">{t(PASSWORD_POLICY_HINT_KEY)}</p>
      </div>

      <button type="submit" className="change-password-submit" disabled={isSubmitting}>
        {isSubmitting ? t('changePassword.submitting') : t('changePassword.submit')}
      </button>
    </form>
  );
}
