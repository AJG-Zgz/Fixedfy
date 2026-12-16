/**
 * Códigos estables del contrato de 2FA (spec 004; mapa `TenancyProblemWriter` de
 * BE-04): los propios de 2FA más los reutilizados de 002/003 que estos endpoints
 * pueden devolver. `NetworkError`/`Unknown` son del cliente (nunca se muestra
 * texto técnico). Cada código tiene su clave `twoFactor.errors.*` en ES/EN
 * (test de paridad i18n).
 */
export const TWO_FACTOR_ERROR_CODES = [
  'TwoFactorCodeInvalid',
  'TwoFactorTokenInvalid',
  'TwoFactorLocked',
  'TwoFactorAlreadyEnabled',
  'TwoFactorNotPending',
  'TwoFactorNotEnabled',
  'TwoFactorMandatory',
  'InvalidCredentials',
  'NoActiveMembership',
  'ValidationFailed',
  'RateLimitExceeded',
  'NetworkError',
  'Unknown',
] as const;

export type TwoFactorErrorCode = (typeof TWO_FACTOR_ERROR_CODES)[number];

const KNOWN_CODES: ReadonlySet<string> = new Set<string>(TWO_FACTOR_ERROR_CODES);

/** Clave i18n (raíz `twoFactor.errors.*`) para cualquier código del server. */
export function twoFactorErrorKey(code: string): string {
  return KNOWN_CODES.has(code) ? `twoFactor.errors.${code}` : 'twoFactor.errors.Unknown';
}
