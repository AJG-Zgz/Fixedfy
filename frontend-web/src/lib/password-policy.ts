import { z } from 'zod';

/**
 * Espejo LOCAL de la política del VO de dominio `Password` (spec 003 §6;
 * backend/src/Fixedfy.Domain.Identity/ValueObjects/Password.cs): mínimo 8,
 * mayúscula + minúscula + dígito + símbolo, máximo 128.
 *
 * Esto es UX (feedback inmediato en los formularios), NO la autoridad: la regla
 * vive en Domain y el backend rechaza igualmente con `400 WeakPassword`
 * (AGENTS §13: la UI no duplica reglas como control de autorización). Los
 * `error` de zod son claves i18n que resuelve `t()`; cada formulario aporta la
 * clave de «campo obligatorio» propia.
 */
export const PASSWORD_MIN_LENGTH = 8;
export const PASSWORD_MAX_LENGTH = 128;

const UPPERCASE = /[A-Z]/u;
const LOWERCASE = /[a-z]/u;
const DIGIT = /[0-9]/u;
/**
 * Símbolo ≈ `char.IsPunctuation || char.IsSymbol` del VO: puntuación ASCII y
 * símbolos Unicode comunes. Los espacios no cuentan como símbolo.
 */
const SYMBOL = /[\p{P}\p{S}]/u;

/**
 * Campo de contraseña que exige la política completa (además del `requiredKey`
 * indicado). Reutilizable en invitación (users) y cambio propio (auth).
 */
export function passwordPolicySchema(requiredKey: string) {
  return z
    .string()
    .min(1, { error: requiredKey })
    .refine((value) => value.length >= PASSWORD_MIN_LENGTH, {
      error: 'passwordPolicy.tooShort',
    })
    .refine((value) => value.length <= PASSWORD_MAX_LENGTH, {
      error: 'passwordPolicy.tooLong',
    })
    .refine((value) => UPPERCASE.test(value), { error: 'passwordPolicy.uppercase' })
    .refine((value) => LOWERCASE.test(value), { error: 'passwordPolicy.lowercase' })
    .refine((value) => DIGIT.test(value), { error: 'passwordPolicy.digit' })
    .refine((value) => SYMBOL.test(value), { error: 'passwordPolicy.symbol' });
}

/** Texto de ayuda de la política (label bajo el campo de contraseña). */
export const PASSWORD_POLICY_HINT_KEY = 'passwordPolicy.hint';
