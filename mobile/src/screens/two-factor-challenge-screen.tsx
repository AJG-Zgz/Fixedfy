import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useState } from 'react';
import { Controller, useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import {
  AccessibilityInfo,
  ActivityIndicator,
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  View,
} from 'react-native';
import { z } from 'zod';

import { authErrorKey, toAuthApiError, type AuthApiError } from '@/features/auth/auth-errors';
import { factorCodeSchema } from '@/features/auth/code-validation';
import type { TwoFactorChallenge } from '@/features/auth/auth-api';

import { RADIUS, SCREEN_COLORS, SPACING } from './theme';

/**
 * Challenge de login en dos pasos (spec 004 US-2, MOB-01). Se monta SOLO con un
 * desafío pendiente en memoria (el login devolvió `two-factor-token` sin
 * access/refresh). El token del desafío NUNCA se persiste: vive en el estado de
 * `LoginScreen` mientras dura el flujo; cancelar o cerrar la app lo descarta
 * (re-login completo).
 *
 * Errores según contrato BE-04 (espejo WEB-01):
 *  - `400 TwoFactorCodeInvalid/ValidationFailed` → reintentable, aviso en el campo.
 *  - `401 TwoFactorTokenInvalid` → mensaje UNIFORME (usado/desconocido/expirado
 *    indistinguibles a propósito): el desafío murió → volver a iniciar sesión.
 *  - `403 TwoFactorLocked` (5 fallos) → mismo escape: login nuevo.
 *  - `429` → `Retry-After` traducido con cuenta atrás.
 * El éxito lo aplica el padre (`onVerify`): sesión idéntica a un login normal.
 */

const challengeSchema = z.object({
  code: factorCodeSchema(
    'twoFactorChallenge.validation.codeRequired',
    'twoFactorChallenge.validation.codeFormat',
  ),
});

type ChallengeFormValues = z.infer<typeof challengeSchema>;

export interface TwoFactorChallengeScreenProps {
  readonly challenge: TwoFactorChallenge;
  /**
   * Canjea el desafío por la sesión. Inyectable en tests; lanza `AuthApiError`
   * con los códigos del contrato (que esta pantalla traduce).
   */
  readonly onVerify: (code: string) => Promise<void>;
  /** Descarta el desafío (cancelar o «volver a iniciar sesión»). */
  readonly onCancel: () => void;
}

/**
 * Clave i18n para los fallos REINTENTABLES (el 401 uniforme y el 403 Locked se
 * gestionan como desafío muerto, no como error de campo).
 */
function retryableErrorKey(error: AuthApiError): string {
  if (error.status === 429 || error.code === 'RateLimitExceeded') {
    return 'twoFactorChallenge.errors.rateLimit';
  }
  if (error.code === 'TwoFactorCodeInvalid' || error.code === 'ValidationFailed') {
    return 'twoFactorChallenge.errors.invalidCode';
  }
  return authErrorKey(error.code);
}

export function TwoFactorChallengeScreen({
  challenge,
  onVerify,
  onCancel,
}: TwoFactorChallengeScreenProps) {
  const { t } = useTranslation();
  const [deadReason, setDeadReason] = useState<'expired' | 'locked' | null>(null);
  const [retryAfterSeconds, setRetryAfterSeconds] = useState<number | null>(null);

  const {
    control,
    handleSubmit,
    setFocus,
    reset,
    setError,
    formState: { isSubmitting },
  } = useForm<ChallengeFormValues>({
    resolver: zodResolver(challengeSchema),
    defaultValues: { code: '' },
  });

  // Cuenta atrás de `Retry-After` (rate limit del verify, 10/15 min por usuario+IP).
  useEffect(() => {
    if (retryAfterSeconds === null || retryAfterSeconds <= 0) {
      return;
    }
    const timer = setTimeout(() => {
      setRetryAfterSeconds((current) => (current === null ? null : Math.max(0, current - 1)));
    }, 1000);
    return () => {
      clearTimeout(timer);
    };
  }, [retryAfterSeconds]);

  // Anuncio accesible del desafío muerto (401 uniforme / 403 Locked).
  useEffect(() => {
    if (deadReason === null) {
      return;
    }
    AccessibilityInfo.announceForAccessibility(
      t(deadReason === 'locked' ? 'twoFactorChallenge.errors.locked' : 'twoFactorChallenge.errors.uniform'),
    );
  }, [deadReason, t]);

  const submit = handleSubmit(
    async (values) => {
      setRetryAfterSeconds(null);
      try {
        await onVerify(values.code.trim());
        // Éxito: el padre establece la sesión (vía `session-store`) y descarta
        // el challenge; la navegación la hace el `SessionGate`.
      } catch (cause) {
        const error = toAuthApiError(cause);
        if (error.code === 'TwoFactorLocked') {
          // 403: 5 códigos inválidos → el desafío quedó inutilizable.
          setDeadReason('locked');
          return;
        }
        if (error.code === 'TwoFactorTokenInvalid' || error.status === 401) {
          // 401 UNIFORME (usado/expirado/ajeno idénticos a propósito, sin
          // oráculo): la UI no distingue la causa, solo «desafío inválido».
          setDeadReason('expired');
          return;
        }
        setRetryAfterSeconds(error.retryAfterSeconds);
        // Limpiar ANTES de fijar el error: `reset` borra los errores del form.
        reset({ code: '' });
        setError('code', { message: retryableErrorKey(error) });
        setFocus('code');
      }
    },
    (formErrors: FieldErrors<ChallengeFormValues>) => {
      if (formErrors.code !== undefined) {
        setFocus('code');
      }
    },
  );

  const waitingForRetry = retryAfterSeconds !== null && retryAfterSeconds > 0;
  const submitDisabled = isSubmitting || waitingForRetry;

  if (deadReason !== null) {
    return (
      <View style={styles.container} testID="two-factor-challenge-screen">
        <Text style={styles.title} accessibilityRole="header">
          {t('twoFactorChallenge.title')}
        </Text>
        <View
          style={styles.alert}
          accessibilityRole="alert"
          accessibilityLiveRegion="polite"
          testID="two-factor-dead-alert"
        >
          <Text style={styles.alertText}>
            {deadReason === 'locked'
              ? t('twoFactorChallenge.errors.locked')
              : t('twoFactorChallenge.errors.uniform')}
          </Text>
        </View>
        <Pressable
          testID="two-factor-relogin"
          accessibilityRole="button"
          accessibilityLabel={t('twoFactorChallenge.backToLogin')}
          onPress={onCancel}
          style={({ pressed }) => [styles.submit, pressed && styles.submitPressed]}
        >
          <Text style={styles.submitText}>{t('twoFactorChallenge.backToLogin')}</Text>
        </Pressable>
      </View>
    );
  }

  const minutes = Math.max(1, Math.round(challenge.expiresIn / 60));

  return (
    <View style={styles.container} testID="two-factor-challenge-screen">
      <Text style={styles.title} accessibilityRole="header">
        {t('twoFactorChallenge.title')}
      </Text>
      <Text style={styles.subtitle}>{t('twoFactorChallenge.description')}</Text>
      <Text style={styles.hint}>{t('twoFactorChallenge.expiresHint', { minutes })}</Text>

      <View style={styles.field}>
        <Text style={styles.label}>{t('twoFactorChallenge.code')}</Text>
        <Controller
          control={control}
          name="code"
          render={({ field: { onChange, onBlur, value }, fieldState }) => (
            <>
              <TextInput
                testID="two-factor-code"
                accessibilityLabel={t('twoFactorChallenge.code')}
                value={value}
                onChangeText={onChange}
                onBlur={onBlur}
                editable={!isSubmitting}
                autoCapitalize="characters"
                autoCorrect={false}
                autoComplete="one-time-code"
                textContentType="oneTimeCode"
                maxLength={11}
                style={[styles.input, fieldState.error !== undefined && styles.inputError]}
              />
              {fieldState.error !== undefined && (
                <Text style={styles.fieldError} accessibilityRole="alert" testID="two-factor-error">
                  {t(fieldState.error.message ?? 'twoFactorChallenge.validation.codeFormat')}
                </Text>
              )}
              {waitingForRetry && (
                <Text style={styles.alertRetry} testID="two-factor-retry">
                  {t('twoFactorChallenge.errors.retryInSeconds', { seconds: retryAfterSeconds })}
                </Text>
              )}
            </>
          )}
        />
      </View>

      <Pressable
        testID="two-factor-verify"
        accessibilityRole="button"
        accessibilityLabel={isSubmitting ? t('twoFactorChallenge.verifying') : t('twoFactorChallenge.verify')}
        accessibilityState={{ disabled: submitDisabled, busy: isSubmitting }}
        disabled={submitDisabled}
        onPress={() => {
          void submit();
        }}
        style={({ pressed }) => [
          styles.submit,
          submitDisabled && styles.submitDisabled,
          pressed && !submitDisabled && styles.submitPressed,
        ]}
      >
        {isSubmitting ? (
          <ActivityIndicator color={SCREEN_COLORS.onPrimary} />
        ) : (
          <Text style={styles.submitText}>{t('twoFactorChallenge.verify')}</Text>
        )}
      </Pressable>

      <Pressable
        testID="two-factor-cancel"
        accessibilityRole="button"
        accessibilityLabel={t('twoFactorChallenge.cancel')}
        accessibilityState={{ disabled: isSubmitting }}
        disabled={isSubmitting}
        onPress={onCancel}
        style={({ pressed }) => [styles.secondary, pressed && styles.submitPressed]}
      >
        <Text style={styles.secondaryText}>{t('twoFactorChallenge.cancel')}</Text>
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    justifyContent: 'center',
    backgroundColor: SCREEN_COLORS.background,
    padding: SPACING.xl,
    gap: SPACING.md,
  },
  title: {
    fontSize: 28,
    fontWeight: '700',
    color: SCREEN_COLORS.textPrimary,
  },
  subtitle: {
    fontSize: 15,
    color: SCREEN_COLORS.textMuted,
    marginBottom: SPACING.sm,
  },
  hint: {
    fontSize: 13,
    color: SCREEN_COLORS.textMuted,
  },
  alert: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.dangerBorder,
    backgroundColor: SCREEN_COLORS.dangerBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.xs,
  },
  alertText: {
    color: SCREEN_COLORS.dangerText,
    fontSize: 14,
  },
  alertRetry: {
    color: SCREEN_COLORS.dangerTextSoft,
    fontSize: 13,
  },
  field: {
    gap: 6,
  },
  label: {
    fontSize: 14,
    fontWeight: '600',
    color: SCREEN_COLORS.textSecondary,
  },
  input: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.md,
    paddingVertical: 10,
    fontSize: 16,
    color: SCREEN_COLORS.textPrimary,
    backgroundColor: SCREEN_COLORS.surface,
    letterSpacing: 2,
  },
  inputError: {
    borderColor: SCREEN_COLORS.dangerBorder,
  },
  fieldError: {
    fontSize: 13,
    color: SCREEN_COLORS.dangerTextSoft,
  },
  submit: {
    marginTop: SPACING.sm,
    borderRadius: RADIUS,
    paddingVertical: 14,
    alignItems: 'center',
    backgroundColor: SCREEN_COLORS.primary,
    minHeight: 48,
    justifyContent: 'center',
  },
  submitDisabled: {
    backgroundColor: SCREEN_COLORS.primaryDisabled,
  },
  submitPressed: {
    opacity: 0.9,
  },
  submitText: {
    color: SCREEN_COLORS.onPrimary,
    fontSize: 16,
    fontWeight: '700',
  },
  secondary: {
    borderRadius: RADIUS,
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    paddingVertical: 14,
    alignItems: 'center',
    justifyContent: 'center',
    minHeight: 48,
  },
  secondaryText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 15,
    fontWeight: '600',
  },
});
