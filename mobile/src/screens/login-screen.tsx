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
import { signIn } from '@/features/auth/auth-service';

const loginSchema = z.object({
  email: z.email({ error: 'auth.validation.emailInvalid' }),
  password: z.string().min(1, { error: 'auth.validation.passwordRequired' }),
});

type LoginFormValues = z.infer<typeof loginSchema>;

const LOGIN_FIELDS = ['email', 'password'] as const;

export interface LoginScreenProps {
  /**
   * Ejecuta el login. Inyectable en tests; por defecto usa la composición real
   * (`auth-service` → api-client generado → session-store).
   */
  readonly onSubmit?: (email: string, password: string) => Promise<void>;
  /** Se invoca solo tras un login correcto (la navegación la hace el gate). */
  readonly onSuccess?: () => void;
}

async function defaultSubmit(email: string, password: string): Promise<void> {
  await signIn({ email, password });
}

/**
 * Pantalla de acceso (spec 002, tarea 6.3): validación zod + RHF, estados de
 * envío y errores ProblemDetails traducidos por `code` estable. Accesible:
 * labels en los campos, `accessibilityState` en el botón, anuncio del error
 * para lectores de pantalla y foco en el primer campo inválido.
 */
export function LoginScreen({ onSubmit, onSuccess }: LoginScreenProps) {
  const { t } = useTranslation();
  const performLogin = onSubmit ?? defaultSubmit;
  const [serverError, setServerError] = useState<AuthApiError | null>(null);
  const [retryAfterSeconds, setRetryAfterSeconds] = useState<number | null>(null);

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
        await performLogin(values.email, values.password);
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
          <ActivityIndicator color="#FFFFFF" />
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
    backgroundColor: '#0B1220',
    padding: 24,
    gap: 12,
  },
  title: {
    fontSize: 28,
    fontWeight: '700',
    color: '#FFFFFF',
  },
  subtitle: {
    fontSize: 15,
    color: '#94A3B8',
    marginBottom: 8,
  },
  alert: {
    borderWidth: 1,
    borderColor: '#F87171',
    backgroundColor: '#3F1D1D',
    borderRadius: 8,
    padding: 12,
    gap: 4,
  },
  alertText: {
    color: '#FECACA',
    fontSize: 14,
  },
  alertRetry: {
    color: '#FCA5A5',
    fontSize: 13,
  },
  field: {
    gap: 6,
  },
  label: {
    fontSize: 14,
    fontWeight: '600',
    color: '#E2E8F0',
  },
  input: {
    borderWidth: 1,
    borderColor: '#334155',
    borderRadius: 8,
    paddingHorizontal: 12,
    paddingVertical: 10,
    fontSize: 16,
    color: '#FFFFFF',
    backgroundColor: '#111827',
  },
  inputError: {
    borderColor: '#F87171',
  },
  fieldError: {
    fontSize: 13,
    color: '#FCA5A5',
  },
  submit: {
    marginTop: 8,
    borderRadius: 8,
    paddingVertical: 14,
    alignItems: 'center',
    backgroundColor: '#208AEF',
    minHeight: 48,
    justifyContent: 'center',
  },
  submitDisabled: {
    backgroundColor: '#1E3A5F',
  },
  submitPressed: {
    opacity: 0.9,
  },
  submitText: {
    color: '#FFFFFF',
    fontSize: 16,
    fontWeight: '700',
  },
});
