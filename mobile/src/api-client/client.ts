import createClient from 'openapi-fetch';

import type { paths } from './schema';
import { getAuthSession, type AuthSessionBridge } from './session-bridge';

/**
 * Cliente generado del contrato OpenAPI (spec 001 §4 / spec 002 T6.1).
 * Patrón idéntico al web: `openapi-typescript` (tipos) + `openapi-fetch` (runtime).
 * NO usar `fetch` suelto en la app (AGENTS.md §5): pasar siempre por aquí.
 *
 * El fixture `fixtures/swagger.sample.json` es la fuente mientras el backend no
 * expone swagger en vivo; `npm run generate:api-client` regenera el contrato.
 *
 * ## Sesión (spec 002)
 * - Transporte con `credentials: 'include'`: la cookie httpOnly `refreshToken`
 *   viaja en login/refresh/logout. El refresh token NUNCA está en JS.
 * - `Authorization: Bearer <accessToken>` se adjunta desde el puente de sesión.
 * - Ante `401` de una ruta protegida: UN refresh single-flight compartido por
 *   peticiones concurrentes y UN reintento.
 * - Login/refresh/logout quedan fuera del ciclo (sin bucles de refresco).
 * - Si el refresh falla, se delega en `onSessionExpired()` del puente: limpiar
 *   sesión y navegar es responsabilidad de la composición/UI, nunca del cliente
 *   (el api-client no importa `expo-router`).
 */

export type FixedfyApiClient = ReturnType<typeof createApiClient>;

/** Fetch inyectable compatible con openapi-fetch (en tests evita la red). */
export type ApiFetch = (request: Request, init?: RequestInit) => Promise<Response>;

export interface ApiClientOptions {
  /** Origen de la API (p. ej. https://api.fixedfy.example). Sin secretos en el bundle. */
  baseUrl: string;
  /**
   * Provisiona cabeceras por petición (X-Tenant-Slug, trazabilidad…) vía
   * middleware de openapi-fetch.
   */
  headers?: () => Record<string, string>;
  /** `include` por defecto: necesario para la cookie httpOnly de refresh. */
  credentials?: RequestCredentials;
  /** Transporte real; inyectable en tests (por defecto `globalThis.fetch`). */
  fetch?: ApiFetch;
  /** Fuente de sesión; inyectable en tests (por defecto el puente registrado). */
  getSession?: () => AuthSessionBridge | null;
}

/** Endpoints de auth que NUNCA entran en el ciclo 401 → refresh → reintento. */
const AUTH_ENDPOINT_SUFFIXES = [
  '/api/v1/auth/login',
  // Spec 004 US-2 (MOB-01): `auth/2fa/verify` es PRE-sesión (no hay cookie que
  // rotar) y su 401 es UNIFORME a propósito (TwoFactorTokenInvalid). Debe llegar
  // intacto a la pantalla de challenge sin disparar el refresh ni la expiración
  // de sesión (entrega crítica de WEB-01).
  '/api/v1/auth/2fa/verify',
  '/api/v1/auth/refresh',
  '/api/v1/auth/logout',
] as const;

function pathnameOf(url: string): string {
  // Sin `URL` (implementación incompleta en RN): quita esquema + host y query.
  const withoutOrigin = url.replace(/^[a-z][a-z0-9+.-]*:\/\/[^/]+/iu, '');
  const path = withoutOrigin.split(/[?#]/u)[0] ?? '';
  return path === '' ? '/' : path;
}

function isAuthEndpoint(url: string): boolean {
  const path = pathnameOf(url);
  // `endsWith` tolera prefijos de proxy/base; se ignora una barra final.
  const normalized = path.length > 1 && path.endsWith('/') ? path.slice(0, -1) : path;
  return AUTH_ENDPOINT_SUFFIXES.some((endpoint) => normalized.endsWith(endpoint));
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

export function createApiClient({
  baseUrl,
  headers,
  credentials = 'include',
  fetch,
  getSession,
}: ApiClientOptions) {
  // Leer `globalThis.fetch` en cada llamada (los tests lo reemplazan).
  const baseFetch: ApiFetch = fetch ?? ((request, init) => globalThis.fetch(request, init));
  const resolveSession = getSession ?? getAuthSession;
  let refreshInFlight: Promise<string | null> | null = null;

  const sessionFetch: ApiFetch = async (request, init) => {
    const session = resolveSession();
    const accessToken = session?.getAccessToken() ?? null;
    // El cuerpo de un Request solo se consume una vez: clonar ANTES de enviar
    // para poder reintentar con el token rotado.
    const retryTemplate = request.clone();

    let response = await baseFetch(withAuthorization(request, accessToken), init);

    if (response.status !== 401 || session === null || isAuthEndpoint(request.url)) {
      return response;
    }

    refreshInFlight ??= Promise.resolve()
      .then(() => session.refresh())
      .catch(() => null)
      .finally(() => {
        refreshInFlight = null;
      });

    const refreshedToken = await refreshInFlight;
    if (refreshedToken === null) {
      session.onSessionExpired();
      return response;
    }

    response = await baseFetch(withAuthorization(retryTemplate, refreshedToken), init);
    return response;
  };

  const client = createClient<paths>({
    baseUrl,
    credentials,
    fetch: sessionFetch,
  });

  if (headers) {
    client.use({
      onRequest({ request }) {
        for (const [name, value] of Object.entries(headers())) {
          request.headers.set(name, value);
        }
        return request;
      },
    });
  }

  return client;
}

export type { paths } from './schema';
