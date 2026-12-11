import type { ApiFetch } from '../../../api-client';
import { getAuthSession, type AuthSessionBridge } from '../auth-session';

/**
 * Endpoints de autenticación que NUNCA deben entrar en el ciclo 401 → refresh →
 * reintento: login/refresh no pueden refrescarse a sí mismos (bucle) y logout
 * se está desmontando igualmente, así que un 401 se devuelve tal cual.
 */
const AUTH_ENDPOINTS = ['/api/v1/auth/login', '/api/v1/auth/refresh', '/api/v1/auth/logout'] as const;

/**
 * Endpoints EXENTOS de la DETECCIÓN del gate (H6): `me/change-password` es uno de
 * los tres exentos por el backend (jamás devuelve `PasswordChangeRequired`) y los
 * de auth tienen contratos propios de 401/403. Vigilarlos sería ruido.
 */
const GATE_EXEMPT_PATHS = [...AUTH_ENDPOINTS, '/api/v1/me/change-password'] as const;

/** Código estable del gate transversal (spec 003 US-6/H6). */
const PASSWORD_CHANGE_REQUIRED_CODE = 'PasswordChangeRequired';

export interface SessionFetchDeps {
  /** Transporte real; inyectable en tests (por defecto `globalThis.fetch`). */
  readonly baseFetch?: ApiFetch;
  /** Fuente de sesión; inyectable en tests (por defecto el puente del store). */
  readonly getSession?: () => AuthSessionBridge | null;
}

const browserFetch: ApiFetch = (request) => globalThis.fetch(request);

function pathOf(url: string): string | null {
  try {
    return new URL(url, 'http://localhost').pathname;
  } catch {
    return null;
  }
}

/** Normaliza para comparar con `endsWith` tolerando prefijo de proxy y barra final. */
function normalizedPath(url: string): string | null {
  const path = pathOf(url);
  if (path === null) {
    return null;
  }
  return path.length > 1 && path.endsWith('/') ? path.slice(0, -1) : path;
}

function isAuthEndpoint(url: string): boolean {
  const path = normalizedPath(url);
  if (path === null) {
    return false;
  }
  return AUTH_ENDPOINTS.some((endpoint) => path.endsWith(endpoint));
}

function isGateExempt(url: string): boolean {
  const path = normalizedPath(url);
  if (path === null) {
    return false;
  }
  return GATE_EXEMPT_PATHS.some((endpoint) => path.endsWith(endpoint));
}

function problemCodeOf(body: unknown): string | null {
  if (typeof body !== 'object' || body === null || !('code' in body)) {
    return null;
  }
  const raw: unknown = body.code;
  return typeof raw === 'string' ? raw : null;
}

/**
 * Inspecciona (sin consumir el cuerpo que leerá openapi-fetch) un `403` de una
 * ruta protegida: si el ProblemDetails trae `code: PasswordChangeRequired`,
 * notifica al store para que el provider redirija y el guard bloquee la app.
 * Un cuerpo no JSON (proxy/WAF) o un 403 de otro código se ignoran.
 */
async function detectPasswordChangeGate(response: Response, session: AuthSessionBridge): Promise<void> {
  if (response.status !== 403) {
    return;
  }
  try {
    const body: unknown = await response.clone().json();
    if (problemCodeOf(body) === PASSWORD_CHANGE_REQUIRED_CODE) {
      session.onPasswordChangeRequired();
    }
  } catch {
    // Sin ProblemDetails parseable: nada que notificar (el 403 se propaga igual).
  }
}

function withAuthorization(request: Request, token: string | null): Request {
  const headers = new Headers(request.headers);
  if (token === null || token === '') {
    headers.delete('authorization');
  } else {
    headers.set('authorization', `Bearer ${token}`);
  }
  return new Request(request, { headers });
}

/**
 * Fetch con sesión para el cliente generado:
 * 1. Adjunta `Authorization: Bearer <accessToken>` si hay token en memoria.
 * 2. Ante un `401` de una ruta protegida hace UN único refresh (single-flight
 *    compartido por peticiones concurrentes) y reintenta UNA vez.
 * 3. Si el refresh falla, limpia la sesión y notifica la expiración (redirect
 *    a `/login` lo hace el provider, sin acoplar el middleware al router).
 * 4. Ante un `403 PasswordChangeRequired` de una ruta protegida (incluido el
 *    reintento) marca el gate (H6): el provider navega a `/change-password`.
 *
 * Sin bucles: login/refresh/logout se excluyen y el reintento no se re-intercepta.
 */
export function createSessionFetch(deps: SessionFetchDeps = {}): ApiFetch {
  const baseFetch = deps.baseFetch ?? browserFetch;
  const getSession = deps.getSession ?? getAuthSession;
  let refreshInFlight: Promise<string | null> | null = null;

  function singleFlightRefresh(session: AuthSessionBridge): Promise<string | null> {
    refreshInFlight ??= Promise.resolve()
      .then(() => session.refresh())
      .catch(() => null)
      .finally(() => {
        refreshInFlight = null;
      });
    return refreshInFlight;
  }

  return async (request) => {
    const session = getSession();
    const accessToken = session?.getAccessToken() ?? null;
    const gateWatched = session !== null && !isGateExempt(request.url);
    // El cuerpo de un Request solo se consume una vez: se clona ANTES de enviar
    // para poder reintentar con el token rotado.
    const retryTemplate = request.clone();
    let response = await baseFetch(withAuthorization(request.clone(), accessToken));

    if (session !== null && gateWatched && response.status === 403) {
      await detectPasswordChangeGate(response, session);
    }

    if (response.status !== 401 || session === null || isAuthEndpoint(request.url)) {
      return response;
    }

    const refreshedToken = await singleFlightRefresh(session);
    if (refreshedToken === null) {
      session.onSessionExpired();
      return response;
    }

    response = await baseFetch(withAuthorization(retryTemplate, refreshedToken));
    if (gateWatched && response.status === 403) {
      await detectPasswordChangeGate(response, session);
    }
    return response;
  };
}
