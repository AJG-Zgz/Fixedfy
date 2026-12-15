import { z } from 'zod';

/**
 * Validación LOCAL de los códigos del contrato 2FA (spec 004). UX inmediata, NO
 * autoridad: el backend revalida TOTP (RFC 6238, ventana ±1) o código de
 * recuperación y responde `400 TwoFactorCodeInvalid` igualmente (AGENTS §13).
 *
 * Formatos del contrato:
 *  - TOTP: 6 dígitos (`Rfc6238TotpVerifier`).
 *  - Código de recuperación: `xxxxx-xxxxx` sobre A-Z0-9 (`RecoveryCodeGenerator`,
 *    H-18); el servidor normaliza (sin guion, minúsculas), la UI admite ambas.
 */
const TOTP_PATTERN = /^\d{6}$/u;
const RECOVERY_PATTERN = /^[A-Z0-9]{5}-?[A-Z0-9]{5}$/u;

export function isTotp(value: string): boolean {
  return TOTP_PATTERN.test(value.trim());
}

export function isRecoveryCode(value: string): boolean {
  return RECOVERY_PATTERN.test(value.trim().toUpperCase());
}

/** Campo que exige un TOTP de 6 dígitos (activación del enrolamiento). */
export function totpSchema(requiredKey: string) {
  return z
    .string()
    .trim()
    .min(1, { error: requiredKey })
    .refine(isTotp, { error: 'twoFactor.validation.totpFormat' });
}

/** Campo que acepta TOTP o código de recuperación (challenge, regenerar, desactivar). */
export function factorCodeSchema(requiredKey: string) {
  return z
    .string()
    .trim()
    .min(1, { error: requiredKey })
    .refine((value) => isTotp(value) || isRecoveryCode(value), {
      error: 'twoFactor.validation.codeFormat',
    });
}
