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

import {
  authErrorKey,
  toAuthApiError,
  type AuthApiError,
} from '@/features/auth/auth-errors';
import { completeTwoFactorSignIn, signIn } from '@/features/auth/auth-service';
import { useOptionalSession } from '@/features/auth/session-context';
import type { LoginResult, TwoFactorChallenge } from '@/features/auth/auth-api';

import { RADIUS, SCREEN_COLORS, SPACING } from './theme';
import { TwoFactorChallengeScreen } from './two-factor-challenge-screen';

const loginSchema = z.object({
  email: z.email({ error: 'auth.validation.emailInvalid' }),
  password: z.string().min(1, { error: 'auth.validation.passwordRequired' }),
});

type LoginFormValues = z.infer<typeof loginSchema>;

const LOGIN_FIELDS = ['email', 'password'] as const;

export interface LoginScreenProps {
  /**
   * Ejecuta el login. Inyectable en tests; por defecto usa la composición real
   * (`session-context` si hay provider, `auth-service` en caso contrario).
   * Devuelve el resultado discriminado del contrato (spec 004): con 2FA
   * activado la pantalla abre el challenge; `void`/`undefined` se trata como
   * login normal (retrocompatible).
   */
  readonly onSubmit?: (email: string, password: string) => Promise<LoginResult | void>;
  /**
   * Canjea el desafío por la sesión (segundo paso). Inyectable en tests; por
   * defecto `session-context.completeTwoFactor` o `auth-service`.
   */
  readonly onVerifyTwoFactor?: (twoFactorToken: string, code: string) => Promise<void>;
  /** Se invoca solo tras una sesión establecida (la navegación la hace el gate). */
  readonly onSuccess?: () => void;
}

/**
 * Pantalla de acceso (spec 002 T6.3 + spec 004 MOB-01): validación zod + RHF,
 * estados de envío y errores ProblemDetails traducidos por `code` estable.
 * Accesible: labels en los campos, `accessibilityState` en el botón, anuncio
 * del error para lectores de pantalla y foco en el primer campo inválido.
 *
 * Con 2FA (US-2): si el login responde `two-factor-token` sin sesión, la
 * pantalla cambia a `TwoFactorChallengeScreen` manteniendo el desafío SOLO en
 * memoria de este estado de flujo — nunca en SecureStore ni en storage
 * persistente, y sin pasar por parámetros de ruta (evita exponer el token en
 * URLs/deep links, MASVS-PLATFORM/STORAGE). Cancelar o fallar con 401 uniforme
 * / 403 Locked descarta el desafío y devuelve al login normal.
 */
export function LoginScreen({ onSubmit, onVerifyTwoFactor, onSuccess }: LoginScreenProps) {
  const { t } = useTranslation();
  const session = useOptionalSession();
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const [retryAfterSeconds, setRetryAfterSeconds] = useState<number | null>(null);
  const [challenge, setChallenge] = useState<TwoFactorChallenge | null>(null);

  const performLogin =
    onSubmit ??
    ((email: string, password: string) =>
      session !== null ? session.signIn({ email, password }) : signIn({ email, password }));

  const performVerify =
    onVerifyTwoFactor ??
    ((twoFactorToken: string, code: string) =>
      session !== null
        ? session.completeTwoFactor(twoFactorToken, code)
        : completeTwoFactorSignIn(twoFactorToken, code));

  const {
    control,
    handleSubmit,
    setFocus,
    formState: { isSubmitting },
  } = useForm<LoginFormValues>({
    resolver: zodResolver(loginSchema),
    defaultValues: { email: '', password: '' },
  });

  // Cuenta atrás de `retry-after-seconds` / `Retry-After` (lockout / rate limit).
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

  // Anuncio accesible del error de servidor (no solo visual).
  useEffect(() => {
    if (serverError === null) {
      return;
    }
    AccessibilityInfo.announceForAccessibility(t(authErrorKey(serverError.code)));
  }, [serverError, t]);

  const submit = handleSubmit(
    async (values) => {
      setServerError(null);
      setRetryAfterSeconds(null);
      try {
        const result = await performLogin(values.email, values.password);
        if (result != null && result.kind === 'two-factor-challenge') {
          // Desafío 2FA: SOLO en memoria del flujo (spec 004, H-05).
          setChallenge(result.challenge);
          return;
        }
        setChallenge(null);
        onSuccess?.();
      } catch (cause) {
        const error = toAuthApiError(cause);
        setServerError(error);
        setRetryAfterSeconds(error.retryAfterSeconds);
      }
    },
    (formErrors: FieldErrors<LoginFormValues>) => {
      const firstInvalid = LOGIN_FIELDS.find((field) => formErrors[field] !== undefined);
      if (firstInvalid === 'email') {
        setFocus('email');
      } else if (firstInvalid === 'password') {
        setFocus('password');
      }
    },
  );

  if (challenge !== null) {
    return (
      <TwoFactorChallengeScreen
        challenge={challenge}
        onVerify={async (code) => {
          await performVerify(challenge.twoFactorToken, code);
          // Sesión establecida por la composición (session-store): el gate
          // navega. El desafío se descarta de la memoria del flujo.
          setChallenge(null);
          onSuccess?.();
        }}
        onCancel={() => {
          setChallenge(null);
        }}
      />
    );
  }

  const waitingForRetry = retryAfterSeconds !== null && retryAfterSeconds > 0;
  const submitDisabled = isSubmitting || waitingForRetry;

  return (
    <View style={styles.container} testID="login-screen">
      <Text style={styles.title} accessibilityRole="header">
        {t('auth.title')}
      </Text>
      <Text style={styles.subtitle}>{t('auth.subtitle')}</Text>

      {serverError !== null && (
        <View
          style={styles.alert}
          accessibilityRole="alert"
          accessibilityLiveRegion="polite"
          testID="login-error"
        >
          <Text style={styles.alertText}>{t(authErrorKey(serverError.code))}</Text>
          {waitingForRetry && (
            <Text style={styles.alertRetry}>
              {t('auth.retryInSeconds', { seconds: retryAfterSeconds })}
            </Text>
          )}
        </View>
      )}

      <View style={styles.field}>
        <Text style={styles.label}>{t('auth.email')}</Text>
        <Controller
          control={control}
          name="email"
          render={({ field: { onChange, onBlur, value }, fieldState }) => (
            <>
              <TextInput
                testID="login-email"
                accessibilityLabel={t('auth.email')}
                value={value}
                onChangeText={onChange}
                onBlur={onBlur}
                editable={!isSubmitting}
                autoCapitalize="none"
                autoCorrect={false}
                keyboardType="email-address"
                textContentType="emailAddress"
                autoComplete="email"
                style={[styles.input, fieldState.error !== undefined && styles.inputError]}
              />
              {fieldState.error !== undefined && (
                <Text style={styles.fieldError} accessibilityRole="alert">
                  {t(fieldState.error.message ?? 'auth.validation.emailInvalid')}
                </Text>
              )}
            </>
          )}
        />
      </View>

      <View style={styles.field}>
        <Text style={styles.label}>{t('auth.password')}</Text>
        <Controller
          control={control}
          name="password"
          render={({ field: { onChange, onBlur, value }, fieldState }) => (
            <>
              <TextInput
                testID="login-password"
                accessibilityLabel={t('auth.password')}
                value={value}
                onChangeText={onChange}
                onBlur={onBlur}
                editable={!isSubmitting}
                secureTextEntry
                textContentType="password"
                autoComplete="current-password"
                style={[styles.input, fieldState.error !== undefined && styles.inputError]}
              />
              {fieldState.error !== undefined && (
                <Text style={styles.fieldError} accessibilityRole="alert">
                  {t(fieldState.error.message ?? 'auth.validation.passwordRequired')}
                </Text>
              )}
            </>
          )}
        />
      </View>

      <Pressable
        testID="login-submit"
        accessibilityRole="button"
        accessibilityLabel={isSubmitting ? t('auth.submitting') : t('auth.submit')}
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
          <Text style={styles.submitText}>{t('auth.submit')}</Text>
        )}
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
});
