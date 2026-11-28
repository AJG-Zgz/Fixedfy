import createClient from 'openapi-fetch';
import type { paths } from './schema';

/**
 * Única capa HTTP del frontend web (AGENTS.md §5: prohibido `fetch` suelto o
 * axios en componentes). Los tipos de `paths` provienen de
 * `src/api-client/schema.ts`, generado desde OpenAPI con openapi-typescript
 * (script `npm run generate:api-client`; NO editar schema.ts a mano).
 */

export const DEFAULT_API_BASE_URL = 'http://localhost:7001';

/** Impl de fetch compatible con openapi-fetch (permite inyectarla en tests). */
export type ApiFetch = (input: Request) => Promise<Response>;

/**
 * Resuelve la URL base de la API: `VITE_API_BASE_URL` (build/dev) o el
 * default de desarrollo del quickstart (README §7).
 */
export function resolveApiBaseUrl(): string {
  return import.meta.env.VITE_API_BASE_URL ?? DEFAULT_API_BASE_URL;
}

export type ApiClient = ReturnType<typeof createClient<paths>>;

/**
 * Crea el cliente tipado. `baseUrl` positional (default configurable);
 * `fetchImpl` existe solo para pruebas de contrato sin red.
 */
export function createApiClient(
  baseUrl: string = resolveApiBaseUrl(),
  fetchImpl?: ApiFetch,
): ApiClient {
  return createClient<paths>(fetchImpl === undefined ? { baseUrl } : { baseUrl, fetch: fetchImpl });
}
