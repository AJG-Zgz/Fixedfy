import type { ApiFetch } from '../../../api-client';
import { getAuthSession, type AuthSessionBridge } from '../auth-session';

/**
 * Endpoints de autenticación que NUNCA deben entrar en el ciclo 401 → refresh →
 * reintento: login/refresh no pueden refrescarse a sí mismos (bucle) y logout
 * se está desmontando igualmente, así que un 401 se devuelve tal cual.
 */
const AUTH_ENDPOINTS = ['/api/v1/auth/login', '/api/v1/auth/refresh', '/api/v1/auth/logout'] as const;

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

function isAuthEndpoint(url: string): boolean {
  const path = pathOf(url);
  if (path === null) {
    return false;
  }
  // `endsWith` tolera un prefijo de proxy/base; se ignora una barra final para
  // que `/auth/login/` tampoco pueda entrar en el ciclo de refresh.
  const normalized = path.length > 1 && path.endsWith('/') ? path.slice(0, -1) : path;
  return AUTH_ENDPOINTS.some((endpoint) => normalized.endsWith(endpoint));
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
    // El cuerpo de un Request solo se consume una vez: se clona ANTES de enviar
    // para poder reintentar con el token rotado.
    const retryTemplate = request.clone();
    let response = await baseFetch(withAuthorization(request.clone(), accessToken));

    if (response.status !== 401 || session === null || isAuthEndpoint(request.url)) {
      return response;
    }

    const refreshedToken = await singleFlightRefresh(session);
    if (refreshedToken === null) {
      session.onSessionExpired();
      return response;
    }

    response = await baseFetch(withAuthorization(retryTemplate, refreshedToken));
    return response;
  };
}
