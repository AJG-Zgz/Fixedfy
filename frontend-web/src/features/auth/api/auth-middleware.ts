import type { ApiFetch } from '../../../api-client';
import { getAuthSession, type AuthSessionBridge } from '../auth-session';

/**
 * Endpoints de autenticación que NUNCA deben entrar en el ciclo 401 → refresh →
 * reintento: login/verify/refresh no pueden refrescarse a sí mismos (bucle) y
 * logout se está desmontando igualmente, así que un 401 se devuelve tal cual.
 * `auth/2fa/verify` (spec 004) es pre-sesión: no hay cookie que rotar y su 401
 * uniforme (`TwoFactorTokenInvalid`) debe llegar intacto a la pantalla de
 * challenge, sin disparar el refresh ni `onSessionExpired`.
 */
const AUTH_ENDPOINTS = [
  '/api/v1/auth/login',
  '/api/v1/auth/2fa/verify',
  '/api/v1/auth/refresh',
  '/api/v1/auth/logout',
] as const;

/**
 * Endpoints EXENTOS de la DETECCIÓN del gate de contraseña (H6): `me/change-password`
 * es uno de los exentos por el backend (jamás devuelve `PasswordChangeRequired`) y los
 * de auth tienen contratos propios de 401/403. Vigilarlos sería ruido.
 */
const PASSWORD_GATE_EXEMPT_PATHS = [...AUTH_ENDPOINTS, '/api/v1/me/change-password'] as const;

/**
 * Rutas exentas SOLO del gate de 2FA (matriz SEC-01/S-01, spec 004): `me/2fa/*`
 * (el admin bloqueado debe poder enrolarse), `me/export` y `DELETE /me` (WEB-02)
 * lo están solo del 2FA — con password pendiente siguen devolviendo
 * `403 PasswordChangeRequired`, que detecta la otra lista. `me/change-password` y
 * `auth/*` están exentos de AMBOS gates, de modo que se heredan aquí también.
 * Vigilar 403 en estas rutas sería ruido (o bucle de redirect en `/me/2fa/*`).
 */
const TWO_FACTOR_GATE_EXEMPT_SUFFIXES = ['/api/v1/me/export', '/api/v1/me'] as const;

/** Código estable del gate transversal de contraseña (spec 003 US-6/H6). */
const PASSWORD_CHANGE_REQUIRED_CODE = 'PasswordChangeRequired';

/** Código estable del gate transversal de 2FA (spec 004 US-3; BE-04 por BD). */
const TWO_FACTOR_REQUIRED_CODE = 'TwoFactorRequired';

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

function isPasswordGateExempt(url: string): boolean {
  const path = normalizedPath(url);
  if (path === null) {
    return false;
  }
  return PASSWORD_GATE_EXEMPT_PATHS.some((endpoint) => path.endsWith(endpoint));
}

/** Exención del gate de 2FA (matriz S-01): auth/* y change-password (ambos) + me/2fa/*, me/export, DELETE /me (solo 2FA). */
function isTwoFactorGateExempt(url: string): boolean {
  const path = normalizedPath(url);
  if (path === null) {
    return false;
  }
  // `me/2fa/*` son cuatro endpoints bajo un prefijo común: coincide por segmento
  // (tolera prefijo de proxy) en lugar de enumerarlos.
  if (path.includes('/api/v1/me/2fa/')) {
    return true;
  }
  return (
    PASSWORD_GATE_EXEMPT_PATHS.some((endpoint) => path.endsWith(endpoint)) ||
    TWO_FACTOR_GATE_EXEMPT_SUFFIXES.some((endpoint) => path.endsWith(endpoint))
  );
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
 * ruta protegida: si el ProblemDetails trae `code: PasswordChangeRequired` o
 * `code: TwoFactorRequired`, notifica al store para que el provider redirija y
 * el guard correspondiente bloquee la app (spec 003 H6 / spec 004 US-3). Un
 * cuerpo no JSON (proxy/WAF) o un 403 de otro código se ignoran. Cada gate se
 * vigila según su propia matriz de exenciones (S-01).
 */
async function detectGates(
  response: Response,
  session: AuthSessionBridge,
  watchPasswordGate: boolean,
  watchTwoFactorGate: boolean,
): Promise<void> {
  if (response.status !== 403 || (!watchPasswordGate && !watchTwoFactorGate)) {
    return;
  }
  try {
    const body: unknown = await response.clone().json();
    const code = problemCodeOf(body);
    if (code === PASSWORD_CHANGE_REQUIRED_CODE && watchPasswordGate) {
      session.onPasswordChangeRequired();
    } else if (code === TWO_FACTOR_REQUIRED_CODE && watchTwoFactorGate) {
      session.onTwoFactorRequired();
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
 * 4. Ante un `403` de una ruta vigilada inspecciona el ProblemDetails y notifica
 *    el gate correspondiente (incluido el reintento): `PasswordChangeRequired`
 *    (H6, provider → `/change-password`) o `TwoFactorRequired` (spec 004 US-3,
 *    provider → `/settings/security`). Cada gate tiene su matriz de exenciones.
 *
 * Sin bucles: login/auth-2fa-verify/refresh/logout se excluyen y el reintento no
 * se re-intercepta.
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
    const passwordGateWatched = session !== null && !isPasswordGateExempt(request.url);
    const twoFactorGateWatched = session !== null && !isTwoFactorGateExempt(request.url);
    // El cuerpo de un Request solo se consume una vez: se clona ANTES de enviar
    // para poder reintentar con el token rotado.
    const retryTemplate = request.clone();
    let response = await baseFetch(withAuthorization(request.clone(), accessToken));

    if (session !== null) {
      await detectGates(response, session, passwordGateWatched, twoFactorGateWatched);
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
    await detectGates(response, session, passwordGateWatched, twoFactorGateWatched);
    return response;
  };
}
