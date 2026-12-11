/**
 * Códigos estables del contrato de tenancy que la UI de usuarios puede recibir
 * (mapa verificado en backend `TenancyProblemWriter.Map` + políticas de 003):
 * `Forbidden` (403 sin permiso/membership), `EmailNotAvailable` (409 genérico,
 * F-01: no distingue intra-org ni cross-org), `SelfManagement` (409),
 * `LastActiveAdmin` (422), `UserNotFound` (404 sin filtrar existencias),
 * `InvalidTransition` (409), `InvalidRole`/`WeakPassword`/`ValidationFailed`
 * (400), `NoActiveMembership` (403). `NetworkError`/`Unknown` del cliente.
 */
export const USERS_ERROR_CODES = [
  'Forbidden',
  'EmailNotAvailable',
  'SelfManagement',
  'LastActiveAdmin',
  'UserNotFound',
  'InvalidTransition',
  'InvalidRole',
  'WeakPassword',
  'ValidationFailed',
  'NoActiveMembership',
  'NetworkError',
  'Unknown',
] as const;

export type UsersErrorCode = (typeof USERS_ERROR_CODES)[number];

const KNOWN_CODES: ReadonlySet<string> = new Set<string>(USERS_ERROR_CODES);

/** Clave i18n (raíz `users.errors.*`) para cualquier código del server. */
export function userErrorKey(code: string): string {
  return KNOWN_CODES.has(code) ? `users.errors.${code}` : 'users.errors.Unknown';
}
