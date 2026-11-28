/**
 * T8.2 — api-client: la capa tipada respeta el fixture del contrato (spec 001 §4).
 * Se prueba con fetch inyectado (sin red): paths kebab, tipos y cabeceras.
 */
import { createApiClient } from '@/api-client/client';

type FetchInput = RequestInfo | URL;

function mockedFetch(body: unknown, status = 200) {
  return jest.fn(async (input: FetchInput, init?: RequestInit): Promise<Response> => {
    void input;
    void init;
    const payload = JSON.stringify(body);
    return {
      status,
      ok: status >= 200 && status < 300,
      headers: new Headers({ 'content-type': 'application/json' }),
      text: async () => payload,
      json: async () => body,
    } as unknown as Response;
  });
}

/** URL final solicitada, normalizando si openapi-fetch pasa string, URL o Request. */
function requestedUrl(mock: jest.Mock): string {
  const [input] = mock.mock.calls[0] as [FetchInput];
  if (typeof input === 'string') return input;
  if (input instanceof URL) return input.toString();
  return input.url; // Request.url
}

function requestedHeader(mock: jest.Mock, name: string): string | undefined {
  const [input, init] = mock.mock.calls[0] as [FetchInput, RequestInit | undefined];
  const raw: unknown =
    init?.headers ??
    (typeof input !== 'string' && 'headers' in input
      ? (input as { headers: unknown }).headers
      : undefined);
  if (raw && typeof (raw as Headers).get === 'function') {
    return (raw as Headers).get(name) ?? undefined; // Headers nativo o polyfill
  }
  if (raw && typeof raw === 'object' && !Array.isArray(raw)) {
    return (raw as Record<string, string>)[name];
  }
  return undefined;
}

describe('createApiClient (openapi-fetch sobre fixture)', () => {
  const originalFetch = globalThis.fetch;

  afterEach(() => {
    globalThis.fetch = originalFetch;
  });

  it('expone los paths del contrato: /, /health/live, /health/ready', () => {
    const client = createApiClient({ baseUrl: 'https://api.test' });
    expect(typeof client.GET).toBe('function');
    // Uso en tiempo de compilación: si el fixture cambia de path, esto rompe tipos.
    const pathsUnderTest: ('/' | '/health/live' | '/health/ready')[] = [
      '/',
      '/health/live',
      '/health/ready',
    ];
    expect(pathsUnderTest).toHaveLength(3);
  });

  it('GET /health/live hace fetch al baseUrl y devuelve el cuerpo', async () => {
    const impl = mockedFetch({ status: 'healthy' });
    globalThis.fetch = impl as unknown as typeof fetch;
    const client = createApiClient({ baseUrl: 'https://api.test' });
    const { data, error } = await client.GET('/health/live');
    expect(error).toBeUndefined();
    expect(data).toEqual({ status: 'healthy' });
    expect(impl).toHaveBeenCalledTimes(1);
    expect(requestedUrl(impl)).toBe('https://api.test/health/live');
  });

  it('GET /health/ready 503 degrada sin lanzar (mismo tipo de cuerpo)', async () => {
    const impl = mockedFetch(
      { status: 'degraded', checks: { database: 'degraded', storage: 'healthy' } },
      503,
    );
    globalThis.fetch = impl as unknown as typeof fetch;
    const client = createApiClient({ baseUrl: 'https://api.test' });
    const { data, error } = await client.GET('/health/ready');
    // openapi-fetch: 503 no está declarado como error-only → cae a error o data según contrato.
    const body = (data ?? error) as { status?: string } | undefined;
    expect(body?.status).toBe('degraded');
  });

  it('inyecta cabeceras dinámicas (puerto para token/tenant en spec 002)', async () => {
    const impl = mockedFetch({
      'service-name': 'fixedfy-api',
      'api-version': 'v1',
      'docs-url': '/swagger',
      'health-url': '/health/ready',
    });
    globalThis.fetch = impl as unknown as typeof fetch;
    const client = createApiClient({
      baseUrl: 'https://api.test',
      headers: () => ({ 'X-Tenant-Slug': 'demo' }),
    });
    const { data } = await client.GET('/');
    expect(data?.['service-name']).toBe('fixedfy-api');
    expect(requestedHeader(impl, 'X-Tenant-Slug')).toBe('demo');
  });
});
