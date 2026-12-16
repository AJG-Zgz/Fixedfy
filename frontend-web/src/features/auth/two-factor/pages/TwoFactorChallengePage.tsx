import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useRef, useState } from 'react';
import { useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { z } from 'zod';
import { LanguageSwitcher } from '../../../../components/LanguageSwitcher';
import { AuthApiError, toAuthApiError } from '../../api/auth-errors';
import { twoFactorErrorKey } from '../api/two-factor-errors';
import { useAuthStore } from '../../auth-store';
import { factorCodeSchema } from '../lib/code-validation';

/**
 * Challenge de login en dos pasos (spec 004 US-2, ruta `/login/2fa`). Se monta
 * SOLO con un desafío pendiente en memoria (login devolvió
 * `two-factor-required: true` sin tokens); sin desafío redirige a `/login` (el
 * token opaco no se persiste fuera del flujo, H-05).
 *
 * Errores según contrato BE-04:
 *  - `400 TwoFactorCodeInvalid/ValidationFailed` → reintentable, aviso en el campo.
 *  - `401 TwoFactorTokenInvalid` → mensaje UNIFORME (usado/desconocido/expirado
 *    indistinguibles a propósito) que exige volver a iniciar sesión.
 *  - `403 TwoFactorLocked` (5 fallos) → mismo escape: login nuevo.
 *  - `429` → `Retry-After` traducido.
 * El éxito abre la sesión vía el store (mismo camino que el login normal) y
 * navega según el flag de contraseña pendiente.
 */
const challengeSchema = z.object({
  code: factorCodeSchema('twoFactor.validation.codeRequired'),
});

type ChallengeFormValues = z.infer<typeof challengeSchema>;

/**
 * Errores que inutilizan el desafío: ya no hay código válido posible (401
 * uniforme o 403 Locked). El resto (400/429) permite reintentar el formulario.
 */

export function TwoFactorChallengePage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const status = useAuthStore((state) => state.status);
  const challenge = useAuthStore((state) => state.twoFactorChallenge);
  const verifyTwoFactorLogin = useAuthStore((state) => state.verifyTwoFactorLogin);
  const cancelTwoFactorChallenge = useAuthStore((state) => state.cancelTwoFactorChallenge);
  const [deadReason, setDeadReason] = useState<'expired' | 'locked' | null>(null);
  const [retrySeconds, setRetrySeconds] = useState<number | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const {
    register,
    handleSubmit,
    setFocus,
    reset,
    setError,
    clearErrors,
    formState: { errors, isSubmitting },
  } = useForm<ChallengeFormValues>({
    resolver: zodResolver(challengeSchema),
    defaultValues: { code: '' },
  });

  useEffect(() => {
    if (deadReason !== null) {
      alertRef.current?.focus();
    }
  }, [deadReason]);

  if (status === 'authenticated') {
    return <Navigate to="/" replace />;
  }
  if (challenge === null) {
    return <Navigate to="/login" replace />;
  }

  const onSubmit = async (values: ChallengeFormValues): Promise<void> => {
    clearErrors();
    setRetrySeconds(null);
    try {
      await verifyTwoFactorLogin(values.code);
      // Sesión completa abierta (mismo cuerpo que login normal): destino como
      // en LoginPage, respetando el gate de contraseña si además estuviera.
      const passwordChangeRequired = useAuthStore.getState().passwordChangeRequired;
      navigate(passwordChangeRequired ? '/change-password' : '/', { replace: true });
    } catch (cause) {
      const error: AuthApiError = toAuthApiError(cause);
      if (error.code === 'TwoFactorLocked') {
        // 403: el desafío quedó inutilizable por 5 fallos → salida con login nuevo.
        setDeadReason('locked');
        return;
      }
      if (error.code === 'TwoFactorTokenInvalid' || error.status === 401) {
        // 401 UNIFORME (usado/expirado/ajeno idénticos a propósito, sin oráculo):
        // la UI no distingue la causa, solo «enlace inválido → re-login».
        setDeadReason('expired');
        return;
      }
      setRetrySeconds(error.retryAfterSeconds);
      // Limpiar ANTES de fijar el error: `reset` borra los errores del form.
      reset({ code: '' });
      setError('code', { message: twoFactorErrorKey(error.code) });
      setFocus('code');
    }
  };

  const onInvalid = (formErrors: FieldErrors<ChallengeFormValues>): void => {
    if (formErrors.code !== undefined) {
      setFocus('code');
    }
  };

  const backToLogin = (): void => {
    cancelTwoFactorChallenge();
    navigate('/login', { replace: true });
  };

  const codeError = errors.code?.message;
  const minutes = Math.max(1, Math.round(challenge.expiresIn / 60));

  return (
    <div className="login-page">
      <header className="login-header">
        <span className="login-brand">{t('app.title')}</span>
        <LanguageSwitcher />
      </header>
      <main className="login-main">
        <section className="login-card" aria-labelledby="two-factor-challenge-title">
          <h1 id="two-factor-challenge-title">{t('twoFactor.challenge.title')}</h1>
          <p className="login-subtitle">{t('twoFactor.challenge.subtitle')}</p>

          {deadReason !== null ? (
            <div className="alert alert--danger" role="alert" tabIndex={-1} ref={alertRef}>
              <p>
                {deadReason === 'locked'
                  ? t('twoFactor.challenge.locked')
                  : t('twoFactor.challenge.expired')}
              </p>
              <button type="button" className="btn btn-primary" onClick={backToLogin}>
                {t('twoFactor.challenge.relogin')}
              </button>
            </div>
          ) : (
            <>
              <p className="field__hint">{t('twoFactor.challenge.expiresHint', { minutes })}</p>
              <form
                className="two-factor-form"
                noValidate
                onSubmit={(event) => {
                  void handleSubmit(onSubmit, onInvalid)(event);
                }}
              >
                <div className="field">
                  <label className="field__label" htmlFor="two-factor-challenge-code">
                    {t('twoFactor.challenge.codeLabel')}
                  </label>
                  <input
                    id="two-factor-challenge-code"
                    className="input input--otp"
                    autoComplete="one-time-code"
                    maxLength={11}
                    aria-invalid={codeError !== undefined}
                    aria-describedby={
                      codeError !== undefined ? 'two-factor-challenge-code-error' : undefined
                    }
                    {...register('code')}
                  />
                  {codeError !== undefined && (
                    <p id="two-factor-challenge-code-error" className="field__error">
                      {t(codeError)}
                    </p>
                  )}
                  {retrySeconds !== null && (
                    <p className="field__hint">
                      {t('twoFactor.retryInSeconds', { seconds: retrySeconds })}
                    </p>
                  )}
                </div>
                <button
                  type="submit"
                  className="btn btn-primary btn--block"
                  disabled={isSubmitting}
                  aria-busy={isSubmitting}
                >
                  {isSubmitting ? t('twoFactor.challenge.submitting') : t('twoFactor.challenge.submit')}
                </button>
              </form>
              <p className="two-factor-challenge__relogin">
                <button type="button" className="link-button" onClick={backToLogin}>
                  {t('twoFactor.challenge.relogin')}
                </button>
              </p>
            </>
          )}
        </section>
      </main>
    </div>
  );
}
