/**
 * Códigos estables del contrato RGPD (spec 004 US-7; mapa `TenancyProblemWriter`
 * de BE-04) para `GET me/export` y `DELETE /me`. Un mismo código significa cosas
 * distintas según la acción (401 `InvalidCredentials`: sesión caducada al
 * exportar vs. contraseña incorrecta al borrar), así que cada acción tiene su
 * lista y su raíz de claves (`privacy.export.errors.*` / `privacy.delete.errors.*`)
 * con texto propio. `NetworkError`/`Unknown` son del cliente (nunca se muestra
 * texto técnico). Cada código tiene su traducción ES/EN (test de paridad i18n).
 */

export const PRIVACY_EXPORT_ERROR_CODES = [
  'InvalidCredentials',
  'RateLimitExceeded',
  'NetworkError',
  'Unknown',
] as const;

export type PrivacyExportErrorCode = (typeof PRIVACY_EXPORT_ERROR_CODES)[number];

const KNOWN_EXPORT_CODES: ReadonlySet<string> = new Set<string>(PRIVACY_EXPORT_ERROR_CODES);

/** Clave i18n (raíz `privacy.export.errors.*`) para cualquier código del export. */
export function privacyExportErrorKey(code: string): string {
  return KNOWN_EXPORT_CODES.has(code)
    ? `privacy.export.errors.${code}`
    : 'privacy.export.errors.Unknown';
}

export const PRIVACY_DELETE_ERROR_CODES = [
  'InvalidCredentials',
  'TwoFactorCodeInvalid',
  'ValidationFailed',
  'LastActiveAdmin',
  'RateLimitExceeded',
  'NetworkError',
  'Unknown',
] as const;

export type PrivacyDeleteErrorCode = (typeof PRIVACY_DELETE_ERROR_CODES)[number];

const KNOWN_DELETE_CODES: ReadonlySet<string> = new Set<string>(PRIVACY_DELETE_ERROR_CODES);

/**
 * Clave i18n (raíz `privacy.delete.errors.*`) para cualquier código del borrado.
 * `LastActiveAdmin` (422) exige explicación propia: el último TenantAdmin activo
 * debe transferir el rol antes de borrarse (sin transferencia en MVP).
 */
export function privacyDeleteErrorKey(code: string): string {
  return KNOWN_DELETE_CODES.has(code)
    ? `privacy.delete.errors.${code}`
    : 'privacy.delete.errors.Unknown';
}
