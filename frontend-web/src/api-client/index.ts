import createClient from 'openapi-fetch';
import type { paths } from './schema';

/**
 * Única capa HTTP del frontend web (AGENTS.md §5: prohibido `fetch` suelto o
 * axios en componentes). Los tipos de `paths` provienen de
 * `src/api-client/schema.ts`, generado desde OpenAPI con openapi-typescript
 * (script `npm run generate:api-client`; NO editar schema.ts a mano).
 *
 * ## BE-10 (OWASP 10.2; ASVS V9 / MASVS-NETWORK): resolución de la URL base
 *
 * Decisión: sin `VITE_API_BASE_URL` el default es **same-origin** (`''`), no
 * un prefijo como `/api` ni un `http://localhost:7001` hardcodeado (como antes):
 *
 * 1. El contrato OpenAPI generado declara rutas desde la RAÍZ del host backend
 *    (`/`, `/health/live`, `/health/ready` y, según `ApiConventions` del
 *    backend, el futuro `/api/v1/...`). Ante un proxy inverso (nginx en el
 *    despliegue) esas rutas se reenvían sin reescritura; un prefijo `/api`
 *    produciría `/api/api/v1/...` y rompería `/health/*` y `/`. Por eso la
 *    base same-origin correcta es la cadena vacía: openapi-fetch concatena
 *    `baseUrl + path` y el navegador resuelve la ruta relativa contra
 *    `window.location.origin`.
 * 2. En PRODUCCIÓN el despliegue debe exponer la API bajo el mismo origen que
 *    la web (proxy que rutee `/`, `/health/*`, `/api/v1/*` al backend) o fijar
 *    `VITE_API_BASE_URL=https://api.<dominio>` en el build; el bundle no debe
 *    contener URLs de desarrollo en texto plano (V9.1: todo tráfico remoto
 *    sobre TLS).
 * 3. En DESARROLLO (`npm run dev` en :5173, API en :7000/:7001 — README §7) **NO
 *    se define** la variable: la sesión (cookie de refresh `SameSite=Strict`,
 *    CORS sin credenciales) exige same-origin y `vite.config.ts` ya proxia
 *    `/api` y `/health` al backend (destino configurable con `VITE_PROXY_TARGET`
 *    en el entorno del proceso de Vite, no en `.env.local`). La plantilla
 *    `frontend-web/.env.example` documenta `VITE_API_BASE_URL=http://localhost:7000`
 *    comentada y el criterio completo; descomentar la variable solo para un
 *    origen explícito sin proxy (p. ej. build contra `https://api.<dominio>`).
 *
 * Validación de `VITE_API_BASE_URL` (ASVS V9.1, MASVS-NETWORK): solo `https:`;
 * `http:` únicamente hacia loopback (localhost, 127.0.0.1, [::1]) y solo en
 * dev. Se rechazan otros esquemas (`javascript:`, `data:`, `file:`, …), URLs
 * protocol-relative (`//host`, hereda esquema y cruza origen), cadenas con
 * credenciales en la URL, vacías/espacios y basura no parseable. Rechazo:
 * throw en dev (fail-fast visible para el desarrollador); en prod, fallback
 * same-origin + `console.error` (no tumbar la UI por un build mal configurado).
 */

/** Base vacía: las rutas del contrato resuelven contra el origen de la app. */
export const SAME_ORIGIN_API_BASE_URL = '';

/**
 * Subconjunto de `import.meta.env` que consume {@link resolveApiBaseUrl}
 * (pasar explícito en tests; por defecto se lee `import.meta.env`).
 */
export interface ApiBaseUrlEnv {
  readonly VITE_API_BASE_URL?: string;
  readonly DEV?: boolean;
}

/** Únicos hosts aceptados para `http:` explícito, solo en desarrollo. */
const DEV_HTTP_LOOPBACK_HOSTS: ReadonlySet<string> = new Set([
  'localhost',
  '127.0.0.1',
  '[::1]',
]);

/** Motivo de rechazo legible; `undefined` = valor aceptado. */
type BaseUrlFailure = string | undefined;

function validateApiBaseUrl(candidate: string, isDev: boolean): BaseUrlFailure {
  if (candidate.startsWith('//')) {
    return 'es protocol-relative: hereda el esquema y puede apuntar a otro origen';
  }
  if (candidate.startsWith('/')) {
    return undefined; // ruta absoluta dentro del mismo origen (proxy)
  }
  let url: URL;
  try {
    url = new URL(candidate);
  } catch {
    return 'no es una URL absoluta parseable ni una ruta same-origin (/...)';
  }
  if (url.hostname === '') {
    return 'no define un host';
  }
  if (url.username !== '' || url.password !== '') {
    return 'lleva credenciales en la URL (prohibido: ASVS V9.1)';
  }
  if (url.protocol === 'https:') {
    return undefined;
  }
  if (url.protocol === 'http:') {
    if (!isDev) {
      return 'en producción solo se permite https: (TLS obligatorio)';
    }
    if (!DEV_HTTP_LOOPBACK_HOSTS.has(url.hostname)) {
      return 'en desarrollo http: solo se permite hacia localhost, 127.0.0.1 o [::1]';
    }
    return undefined;
  }
  return `el esquema ${url.protocol} está prohibido (solo https:, o http://loopback en desarrollo)`;
}

/** Quita espacios sobrantes y barras finales (openapi-fetch concatena baseUrl+path). */
function normalizeApiBaseUrl(candidate: string): string {
  return candidate.trim().replace(/\/+$/u, '');
}

/**
 * Resuelve y valida (BE-10) la URL base de la API desde un entorno
 * (`import.meta.env` por defecto). Pura respecto a su argumento.
 */
export function resolveApiBaseUrl(env: ApiBaseUrlEnv = import.meta.env): string {
  const raw = env.VITE_API_BASE_URL;
  if (raw === undefined) {
    return SAME_ORIGIN_API_BASE_URL;
  }
  const isDev = env.DEV === true;
  const candidate = raw.trim();
  const failure =
    candidate === '' ? 'está vacía o contiene solo espacios' : validateApiBaseUrl(candidate, isDev);
  if (failure === undefined) {
    return normalizeApiBaseUrl(candidate);
  }
  const message =
    `[api-client] VITE_API_BASE_URL inválida (${JSON.stringify(raw)}): ${failure}. ` +
    'Corrige la variable o elimínala para usar el mismo origen de la app ' +
    '(https:// o proxy que rutee las rutas del contrato al backend).';
  if (isDev) {
    throw new Error(message);
  }
  console.error(message);
  return SAME_ORIGIN_API_BASE_URL;
}

/** Impl de fetch compatible con openapi-fetch (permite inyectarla en tests). */
export type ApiFetch = (input: Request) => Promise<Response>;

export type ApiClient = ReturnType<typeof createClient<paths>>;

/** Opciones transversales del cliente (p. ej. cookies de sesión httpOnly). */
export interface ApiClientOptions {
  /** `include` hace viajar la cookie `refreshToken` en login/refresh/logout. */
  readonly credentials?: RequestCredentials;
}

/**
 * Crea el cliente tipado. `baseUrl` positional (default: {@link resolveApiBaseUrl}
 * sobre `import.meta.env`, validado per BE-10; un `baseUrl` explícito se usa tal
 * cual, confiando en quien lo pasa); `fetchImpl` existe solo para pruebas de
 * contrato sin red; `options` añade ajustes de transporte (credenciales).
 */
export function createApiClient(
  baseUrl: string = resolveApiBaseUrl(),
  fetchImpl?: ApiFetch,
  options: ApiClientOptions = {},
): ApiClient {
  return createClient<paths>({
    baseUrl,
    ...(fetchImpl === undefined ? {} : { fetch: fetchImpl }),
    ...(options.credentials === undefined ? {} : { credentials: options.credentials }),
  });
}
