import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  createApiClient,
  DEFAULT_API_BASE_URL,
  resolveApiBaseUrl,
  type ApiFetch,
} from '../api-client';

/**
 * T7.2 — el api-client tipado (openapi-fetch + schema generado) es la única
 * capa HTTP: se prueba contra fetch inyectado, sin red real.
 */
function stubFetch(status: number, body: unknown): {
  fetch: ApiFetch;
  requests: Request[];
} {
  const requests: Request[] = [];
  const fetchImpl = vi.fn((request: Request): Promise<Response> => {
    requests.push(request);
    return Promise.resolve(
      new Response(JSON.stringify(body), {
        status,
        headers: { 'content-type': 'application/health+json' },
      }),
    );
  });
  return { fetch: fetchImpl, requests };
}

afterEach(() => {
  vi.unstubAllEnvs();
});

describe('api-client generado (T7.2)', () => {
  it('GET /health/live resuelve la ruta contra el baseUrl', async () => {
    const { fetch, requests } = stubFetch(200, { status: 'healthy' });
    const client = createApiClient('http://api.test', fetch);

    const result = await client.GET('/health/live');

    expect(result.response.status).toBe(200);
    expect(result.data).toEqual({ status: 'healthy' });
    expect(result.error).toBeUndefined();
    expect(requests).toHaveLength(1);
    expect(requests[0]?.url).toBe('http://api.test/health/live');
    expect(requests[0]?.method).toBe('GET');
  });

  it('GET / expone el JSON kebab-case del contrato', async () => {
    const { fetch, requests } = stubFetch(200, {
      'service-name': 'fixedfy-api',
      'api-version': 'v1',
      'docs-url': '/swagger',
      'health-url': '/health/ready',
    });
    const client = createApiClient('http://api.test', fetch);

    const { data } = await client.GET('/');

    // Claves kebab-case tipadas desde el OpenAPI generado.
    expect(data?.['service-name']).toBe('fixedfy-api');
    expect(data?.['api-version']).toBe('v1');
    expect(data?.['docs-url']).toBe('/swagger');
    expect(data?.['health-url']).toBe('/health/ready');
    expect(requests[0]?.url).toBe('http://api.test/');
  });

  it('GET /health/ready 503 cae en `error` con status degraded (sin lanza/excepción)', async () => {
    const { fetch } = stubFetch(503, {
      status: 'degraded',
      checks: { database: 'degraded', storage: 'healthy' },
    });
    const client = createApiClient('http://api.test', fetch);

    const result = await client.GET('/health/ready');

    expect(result.response.status).toBe(503);
    expect(result.data).toBeUndefined();
    expect(result.error).toEqual({
      status: 'degraded',
      checks: { database: 'degraded', storage: 'healthy' },
    });
  });

  it('usa VITE_API_BASE_URL si está definida; si no, el default de dev', () => {
    expect(resolveApiBaseUrl()).toBe(DEFAULT_API_BASE_URL);
    vi.stubEnv('VITE_API_BASE_URL', 'http://api.test');
    expect(resolveApiBaseUrl()).toBe('http://api.test');
  });
});
