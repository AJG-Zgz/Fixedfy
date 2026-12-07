import type { components } from '../../../api-client/schema';

/**
 * Códigos estables del contrato de autenticación (spec 002). Los del backend
 * salen de `AuthErrors.cs` (código corto, sin el prefijo `Auth.`) más el 400
 * global `ValidationFailed`. `NetworkError`/`Unknown` son propios del cliente
 * para no mostrar nunca un mensaje técnico al usuario.
 */
export const AUTH_ERROR_CODES = [
  'InvalidCredentials',
  'AccountLocked',
  'RateLimitExceeded',
  'RateLimiterUnavailable',
  'MissingRefreshToken',
  'InvalidRefreshToken',
  'RefreshExpired',
  'TokenReused',
  'NoActiveMembership',
  'ValidationFailed',
  'NetworkError',
  'Unknown',
] as const;

export type AuthErrorCode = (typeof AUTH_ERROR_CODES)[number];

const KNOWN_AUTH_ERROR_CODES: ReadonlySet<string> = new Set(AUTH_ERROR_CODES);

export function authErrorKey(code: string): string {
  return KNOWN_AUTH_ERROR_CODES.has(code) ? `auth.errors.${code}` : 'auth.errors.Unknown';
}

/** Recursos + `detail` de error de FastEndpoints/ASP.NET (RFC 7807). */
type ProblemDetails = components['schemas']['ProblemDetails'];

export interface AuthApiErrorInit {
  readonly code: string;
  readonly status: number;
  readonly retryAfterSeconds?: number | null;
  readonly fieldErrors?: Readonly<Record<string, readonly string[]>>;
}

/**
 * Error normalizado de la capa auth. Nunca contiene email, password ni tokens:
 * solo el código estable, el status y los metadatos de reintento/validación.
 */
export class AuthApiError extends Error {
  readonly code: string;
  readonly status: number;
  readonly retryAfterSeconds: number | null;
  readonly fieldErrors: Readonly<Record<string, readonly string[]>>;

  constructor(init: AuthApiErrorInit) {
    super(`Auth request failed (${String(init.status)} ${init.code})`);
    this.name = 'AuthApiError';
    this.code = init.code;
    this.status = init.status;
    this.retryAfterSeconds = init.retryAfterSeconds ?? null;
    this.fieldErrors = init.fieldErrors ?? {};
  }
}

/**
 * Convierte una cabecera `Retry-After` (segundos o HTTP-date) o la extensión
 * `retry-after-seconds` del ProblemDetails en segundos utilizables por la UI.
 */
export function parseRetryAfterSeconds(
  value: string | number | null | undefined,
  now: number = Date.now(),
): number | null {
  if (value === null || value === undefined || value === '') {
    return null;
  }
  if (typeof value === 'number') {
    return Number.isFinite(value) && value > 0 ? Math.ceil(value) : null;
  }
  const trimmed = value.trim();
  if (trimmed === '') {
    return null;
  }
  if (/^\d+$/u.test(trimmed)) {
    const seconds = Number.parseInt(trimmed, 10);
    return seconds > 0 ? seconds : null;
  }
  const timestamp = Date.parse(trimmed);
  if (Number.isNaN(timestamp)) {
    return null;
  }
  return Math.max(0, Math.ceil((timestamp - now) / 1000));
}

function fallbackCodeForStatus(status: number): string {
  switch (status) {
    case 400:
      return 'ValidationFailed';
    case 401:
      return 'InvalidCredentials';
    case 429:
      return 'RateLimitExceeded';
    default:
      return 'Unknown';
  }
}

/** Normaliza el `error` de openapi-fetch + la `Response` a `AuthApiError`. */
export function authApiErrorFromResponse(
  problem: ProblemDetails | undefined,
  response: Response,
): AuthApiError {
  // Defensa en runtime: un proxy/WAF puede devolver texto no JSON con 401/429.
  const rawCode: unknown = problem?.code;
  const bodyCode = typeof rawCode === 'string' ? rawCode.trim() : '';
  const code = bodyCode !== '' ? bodyCode : fallbackCodeForStatus(response.status);
  const retryAfterSeconds =
    parseRetryAfterSeconds(problem?.['retry-after-seconds']) ??
    parseRetryAfterSeconds(response.headers.get('Retry-After'));

  return new AuthApiError({
    code,
    status: response.status,
    retryAfterSeconds,
    fieldErrors: problem?.errors ?? {},
  });
}

/** Cualquier fallo de red/parseo se convierte en `NetworkError` sin filtrar detalles. */
export function toAuthApiError(error: unknown): AuthApiError {
  return error instanceof AuthApiError
    ? error
    : new AuthApiError({ code: 'NetworkError', status: 0 });
}
