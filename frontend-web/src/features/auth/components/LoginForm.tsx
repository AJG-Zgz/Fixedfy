import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { authErrorKey, toAuthApiError, type AuthApiError } from '../api/auth-errors';
import { useAuthStore } from '../auth-store';

const loginSchema = z.object({
  email: z.email({ error: 'auth.validation.emailInvalid' }),
  password: z.string().min(1, { error: 'auth.validation.passwordRequired' }),
});

type LoginFormValues = z.infer<typeof loginSchema>;

const LOGIN_FIELDS = ['email', 'password'] as const;

interface LoginFormProps {
  /** Se invoca solo tras un login correcto (la página navega a `/`). */
  readonly onSuccess?: () => void;
}

/**
 * Formulario de acceso (spec 002, tarea 5.3): validación zod + RHF, estados de
 * envío y errores ProblemDetails traducidos por `code` estable. Accesible:
 * labels asociados, `aria-invalid`/`aria-describedby` y foco en el primer error.
 */
export function LoginForm({ onSuccess }: LoginFormProps) {
  const { t } = useTranslation();
  const login = useAuthStore((state) => state.login);
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    setFocus,
    formState: { errors, isSubmitting },
  } = useForm<LoginFormValues>({
    resolver: zodResolver(loginSchema),
    defaultValues: { email: '', password: '' },
  });

  useEffect(() => {
    if (serverError !== null) {
      alertRef.current?.focus();
    }
  }, [serverError]);

  const onSubmit = async (values: LoginFormValues): Promise<void> => {
    setServerError(null);
    try {
      await login(values.email, values.password);
      onSuccess?.();
    } catch (cause) {
      setServerError(toAuthApiError(cause));
    }
  };

  const onInvalid = (formErrors: FieldErrors<LoginFormValues>): void => {
    const firstInvalid = LOGIN_FIELDS.find((field) => formErrors[field] !== undefined);
    if (firstInvalid !== undefined) {
      setFocus(firstInvalid);
    }
  };

  const emailError = errors.email?.message;
  const passwordError = errors.password?.message;

  return (
    <form
      className="login-form"
      noValidate
      onSubmit={(event) => {
        void handleSubmit(onSubmit, onInvalid)(event);
      }}
    >
      {serverError !== null && (
        <div className="form-alert" role="alert" tabIndex={-1} ref={alertRef}>
          <p>{t(authErrorKey(serverError.code))}</p>
          {serverError.retryAfterSeconds !== null && (
            <p className="form-alert__retry">
              {t('auth.retryInSeconds', { seconds: serverError.retryAfterSeconds })}
            </p>
          )}
        </div>
      )}

      <div className="form-field">
        <label htmlFor="login-email">{t('auth.email')}</label>
        <input
          id="login-email"
          type="email"
          autoComplete="email"
          inputMode="email"
          aria-invalid={emailError !== undefined}
          aria-describedby={emailError !== undefined ? 'login-email-error' : undefined}
          {...register('email')}
        />
        {emailError !== undefined && (
          <p id="login-email-error" className="field-error">
            {t(emailError)}
          </p>
        )}
      </div>

      <div className="form-field">
        <label htmlFor="login-password">{t('auth.password')}</label>
        <input
          id="login-password"
          type="password"
          autoComplete="current-password"
          aria-invalid={passwordError !== undefined}
          aria-describedby={passwordError !== undefined ? 'login-password-error' : undefined}
          {...register('password')}
        />
        {passwordError !== undefined && (
          <p id="login-password-error" className="field-error">
            {t(passwordError)}
          </p>
        )}
      </div>

      <button type="submit" className="login-submit" disabled={isSubmitting}>
        {isSubmitting ? t('auth.submitting') : t('auth.submit')}
      </button>
    </form>
  );
}
