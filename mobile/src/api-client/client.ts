import createClient from 'openapi-fetch';

import type { paths } from './schema';

/**
 * Cliente generado del contrato OpenAPI (spec 001 §4).
 * Patrón idéntico al web: `openapi-typescript` (tipos) + `openapi-fetch` (runtime).
 * NO usar `fetch` suelto en la app (AGENTS.md §5): pasar siempre por aquí.
 *
 * El fixture `fixtures/swagger.sample.json` es la fuente mientras el backend no
 * expone swagger en vivo; `npm run generate:api-client` regenera el contrato.
 */
export type FixedfyApiClient = ReturnType<typeof createApiClient>;

export interface ApiClientOptions {
  /** Origen de la API (p. ej. https://localhost:7001). Sin secretos en el bundle. */
  baseUrl: string;
  /**
   * Provisiona cabeceras por petición (Authorization, X-Tenant-Slug…) vía
   * middleware de openapi-fetch. En 001 no hay sesión real; spec 002 enchufará
   * aquí el token del session-store.
   */
  headers?: () => Record<string, string>;
}

export function createApiClient({ baseUrl, headers }: ApiClientOptions) {
  const client = createClient<paths>({
    // HTTPS obligatorio; sin accept-invalid-certs en producción (baseline MAS).
    baseUrl,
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
