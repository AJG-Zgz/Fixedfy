import { z } from 'zod';

/**
 * Validación LOCAL de los códigos del contrato 2FA (spec 004; patrón WEB-01).
 * UX inmediata, NO autoridad: el backend revalida TOTP (RFC 6238, ventana ±1)
 * o código de recuperación y responde `400 TwoFactorCodeInvalid` igualmente
 * (AGENTS.md §13).
 *
 * Formatos del contrato:
 *  - TOTP: 6 dígitos.
 *  - Código de recuperación: `xxxxx-xxxxx` sobre A-Z0-9; el servidor normaliza
 *    (sin guion, mayúsculas), la UI admite ambas variantes.
 */
const TOTP_PATTERN = /^\d{6}$/u;
const RECOVERY_PATTERN = /^[A-Z0-9]{5}-?[A-Z0-9]{5}$/u;

export function isTotp(value: string): boolean {
  return TOTP_PATTERN.test(value.trim());
}

export function isRecoveryCode(value: string): boolean {
  return RECOVERY_PATTERN.test(value.trim().toUpperCase());
}

/**
 * Campo del challenge: acepta TOTP o código de recuperación. Las claves de
 * error son i18n (`t()` en la pantalla), nunca texto hardcodeado.
 */
export function factorCodeSchema(requiredKey: string, formatKey: string) {
  return z
    .string()
    .trim()
    .min(1, { error: requiredKey })
    .refine((value) => isTotp(value) || isRecoveryCode(value), { error: formatKey });
}
