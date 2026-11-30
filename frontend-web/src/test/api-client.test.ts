import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  createApiClient,
  resolveApiBaseUrl,
  SAME_ORIGIN_API_BASE_URL,
  type ApiFetch,
} from '../api-client';

/**
 * T7.2 — el api-client tipado (openapi-fetch + schema generado) es la única
 * capa HTTP: se prueba contra fetch inyectado, sin red real.
 *
 * BE-10 (OWASP 10.2, ASVS V9 / MASVS-NETWORK): `resolveApiBaseUrl(env)` es
 * pura y valida `VITE_API_BASE_URL`: sin variable => same-origin; https
 * admitida siempre; http solo para loopback en dev; el resto se rechaza
 * (throw en dev, fallback same-origin + console.error en prod).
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
  vi.unstubAllGlobals();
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

  it('sin baseUrl explícita el cliente es same-origin: las rutas resuelven contra el origen de la app', async () => {
    const { fetch, requests } = stubFetch(200, { status: 'healthy' });
    // jsdom no implementa fetch: `globalThis.Request` viene de undici (Node) y
    // rechaza URLs relativas, mientras que un navegador las resuelve contra
    // `location.origin`. Se emula esa semántica para probar la base same-origin.
    vi.stubGlobal(
      'Request',
      class BrowserLikeRequest extends globalThis.Request {
        constructor(input: RequestInfo | URL, init?: RequestInit) {
          super(typeof input === 'string' ? new URL(input, window.location.origin).toString() : input, init);
        }
      },
    );

    // `resolveApiBaseUrl()` con import.meta.env sin VITE_API_BASE_URL => ''.
    const client = createApiClient(SAME_ORIGIN_API_BASE_URL, fetch);

    await client.GET('/health/live');

    const requested = new URL(requests[0]?.url ?? '');
    expect(requested.origin).toBe(window.location.origin);
    expect(requested.pathname).toBe('/health/live');
  });
});

describe('resolveApiBaseUrl — validación BE-10 (V9 / MASVS-NETWORK)', () => {
  describe('desarrollo (DEV=true): throw ante valores inválidos (fail-fast)', () => {
    it('sin VITE_API_BASE_URL devuelve same-origin', () => {
      expect(resolveApiBaseUrl({ DEV: true })).toBe('');
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: undefined, DEV: true })).toBe('');
    });

    it('admite https en cualquier host (p. ej. stack TLS de dev :7001)', () => {
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'https://api.fixedfy.test', DEV: true }))
        .toBe('https://api.fixedfy.test');
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'https://localhost:7001', DEV: true }))
        .toBe('https://localhost:7001');
    });

    it('admite http solo para loopback (quickstart README §7: http://localhost:7000)', () => {
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'http://localhost:7000', DEV: true }))
        .toBe('http://localhost:7000');
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'http://127.0.0.1:7000', DEV: true }))
        .toBe('http://127.0.0.1:7000');
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'http://[::1]:7000', DEV: true }))
        .toBe('http://[::1]:7000');
    });

    it('rechaza http en host remoto (no es loopback)', () => {
      expect(() => resolveApiBaseUrl({ VITE_API_BASE_URL: 'http://api.remoto.test', DEV: true }))
        .toThrow(/VITE_API_BASE_URL/);
    });

    it('rechaza parecidos traicioneros a loopback (localhost.evil.test)', () => {
      expect(() => resolveApiBaseUrl({ VITE_API_BASE_URL: 'http://localhost.evil.test', DEV: true }))
        .toThrow(/VITE_API_BASE_URL/);
    });

    it('rechaza cadenas basura y esquemas peligrosos (javascript:, data:)', () => {
      for (const basura of [
        'javascript:alert(1)',
        'data:text/html,<h1>hola</h1>',
        'file:///etc/passwd',
        'no-es-una-url',
      ]) {
        expect(() => resolveApiBaseUrl({ VITE_API_BASE_URL: basura, DEV: true })).toThrow(
          /VITE_API_BASE_URL/,
        );
      }
    });

    it('rechaza vacío o solo espacios', () => {
      expect(() => resolveApiBaseUrl({ VITE_API_BASE_URL: '', DEV: true })).toThrow(
        /VITE_API_BASE_URL/,
      );
      expect(() => resolveApiBaseUrl({ VITE_API_BASE_URL: '   ', DEV: true })).toThrow(
        /VITE_API_BASE_URL/,
      );
    });

    it('rechaza protocol-relative (//host), que hereda esquema y cruza origen', () => {
      expect(() => resolveApiBaseUrl({ VITE_API_BASE_URL: '//evil.test/api', DEV: true })).toThrow(
        /VITE_API_BASE_URL/,
      );
    });

    it('rechaza credenciales incrustadas en la URL (secretos en URL, ASVS V9.1)', () => {
      expect(
        () =>
          resolveApiBaseUrl({ VITE_API_BASE_URL: 'https://admin:pass@api.fixedfy.test', DEV: true }),
      ).toThrow(/VITE_API_BASE_URL/);
      expect(
        () =>
          resolveApiBaseUrl({ VITE_API_BASE_URL: 'http://admin:pass@localhost:7000', DEV: true }),
      ).toThrow(/VITE_API_BASE_URL/);
    });

    it('admite ruta absoluta same-origin (proxy) y normaliza espacios/barra final', () => {
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: '/backend-root', DEV: true }))
        .toBe('/backend-root');
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: '  http://localhost:7000  ', DEV: true }))
        .toBe('http://localhost:7000');
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'https://api.test/', DEV: true }))
        .toBe('https://api.test');
    });
  });

  describe('producción (DEV=false/ausente): https o same-origin; nada de http', () => {
    it('sin variable devuelve same-origin (nunca http://localhost hardcoded)', () => {
      expect(resolveApiBaseUrl({})).toBe('');
      expect(resolveApiBaseUrl({ DEV: false })).toBe('');
    });

    it('admite https y ruta absoluta same-origin', () => {
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'https://api.fixedfy.test' }))
        .toBe('https://api.fixedfy.test');
      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: '/backend-root' })).toBe('/backend-root');
    });

    it('rechaza http incluso a localhost: fallback same-origin + console.error (no lanza)', () => {
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      expect(resolveApiBaseUrl({ VITE_API_BASE_URL: 'http://localhost:7000' })).toBe('');

      expect(consoleError).toHaveBeenCalledTimes(1);
      expect(String(consoleError.mock.calls[0]?.[0])).toMatch(/VITE_API_BASE_URL/);
    });

    it('rechaza basura/esquemas peligrosos sin tumbar la UI: fallback + console.error', () => {
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      for (const basura of ['javascript:alert(1)', '   ', 'http://api.remoto.test']) {
        expect(resolveApiBaseUrl({ VITE_API_BASE_URL: basura })).toBe(SAME_ORIGIN_API_BASE_URL);
      }

      expect(consoleError).toHaveBeenCalledTimes(3);
    });
  });

  describe('lectura de import.meta.env por defecto', () => {
    it('usa VITE_API_BASE_URL de import.meta.env si está definida; si no, same-origin', () => {
      expect(resolveApiBaseUrl()).toBe(SAME_ORIGIN_API_BASE_URL);

      vi.stubEnv('VITE_API_BASE_URL', 'https://env.test');
      expect(resolveApiBaseUrl()).toBe('https://env.test');

      vi.stubEnv('VITE_API_BASE_URL', 'http://api.test');
      // En vitest import.meta.env.DEV === true: http remoto lanza en dev.
      expect(() => resolveApiBaseUrl()).toThrow(/VITE_API_BASE_URL/);
    });
  });
});
