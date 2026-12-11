/**
 * Códigos estables del contrato que puede devolver `POST /api/v1/me/change-password`
 * (spec 003 US-6; ver mapa en backend `TenancyProblemWriter.Map`): `401
 * InvalidCredentials` (contraseña actual incorrecta), `400 WeakPassword/
 * ValidationFailed`, `403 NoActiveMembership`, `409 PasswordChangeNotRequired`,
 * `429 RateLimitExceeded` (5/min por usuario y por IP, F-07). `NetworkError`/
 * `Unknown` son del cliente (nunca se muestra texto técnico ni del server).
 */
export const CHANGE_PASSWORD_ERROR_CODES = [
  'InvalidCredentials',
  'WeakPassword',
  'ValidationFailed',
  'NoActiveMembership',
  'PasswordChangeNotRequired',
  'RateLimitExceeded',
  'NetworkError',
  'Unknown',
] as const;

export type ChangePasswordErrorCode = (typeof CHANGE_PASSWORD_ERROR_CODES)[number];

const KNOWN_CODES: ReadonlySet<string> = new Set<string>(CHANGE_PASSWORD_ERROR_CODES);

/** Clave i18n (raíz `changePassword.errors.*`) para cualquier código del server. */
export function changePasswordErrorKey(code: string): string {
  return KNOWN_CODES.has(code) ? `changePassword.errors.${code}` : 'changePassword.errors.Unknown';
}
