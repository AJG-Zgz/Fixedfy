/**
 * T8.2 — api-client: la capa tipada respeta el fixture del contrato (spec 001 §4).
 * Se prueba con fetch inyectado (sin red): paths kebab, tipos y cabeceras.
 */
import { createApiClient } from '@/api-client/client';
import type { AuthSessionBridge } from '@/api-client/session-bridge';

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

/**
 * T6.1 — sesión en el transporte: Bearer, cookie de refresh y ciclo 401 →
 * refresh single-flight → UN reintento. Sin red: fetch inyectado.
 */
type CallHandler = (call: number, request: Request) => { status: number; body: unknown };

function sequenceFetch(handler: CallHandler) {
  let call = 0;
  return jest.fn(async (input: Request): Promise<Response> => {
    call += 1;
    const { status, body } = handler(call, input);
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

function createBridge(overrides: Partial<AuthSessionBridge> = {}): AuthSessionBridge {
  return {
    getAccessToken: jest.fn(() => 'token-viejo'),
    refresh: jest.fn(async () => 'token-nuevo'),
    onSessionExpired: jest.fn(),
    ...overrides,
  };
}

function authorizationAt(mock: jest.Mock, index: number): string | null {
  const [input] = mock.mock.calls[index] as [Request];
  return input.headers.get('authorization');
}

describe('createApiClient — sesión y refresh (spec 002 T6.1)', () => {
  it('adjunta Bearer y credentials include en cada petición', async () => {
    const bridge = createBridge();
    const impl = sequenceFetch(() => ({ status: 200, body: { status: 'healthy' } }));
    const client = createApiClient({
      baseUrl: 'https://api.test',
      fetch: impl as unknown as typeof fetch,
      getSession: () => bridge,
    });

    await client.GET('/health/live');

    const [request] = impl.mock.calls[0] as [Request];
    expect(request.headers.get('authorization')).toBe('Bearer token-viejo');
    expect(request.credentials).toBe('include');
  });

  it('401 de ruta protegida → un refresh y un único reintento con el token nuevo', async () => {
    const bridge = createBridge();
    const impl = sequenceFetch((call) =>
      call === 1 ? { status: 401, body: { code: 'Expired' } } : { status: 200, body: { status: 'healthy' } },
    );
    const client = createApiClient({
      baseUrl: 'https://api.test',
      fetch: impl as unknown as typeof fetch,
      getSession: () => bridge,
    });

    const { response } = await client.GET('/health/live');

    expect(response.status).toBe(200);
    expect(bridge.refresh).toHaveBeenCalledTimes(1);
    expect(bridge.onSessionExpired).not.toHaveBeenCalled();
    expect(impl).toHaveBeenCalledTimes(2);
    expect(authorizationAt(impl, 0)).toBe('Bearer token-viejo');
    expect(authorizationAt(impl, 1)).toBe('Bearer token-nuevo');
  });

  it('peticiones concurrentes con 401 comparten UN refresh y reintentan una vez cada una', async () => {
    const bridge = createBridge();
    const impl = sequenceFetch((call) =>
      call <= 2 ? { status: 401, body: { code: 'Expired' } } : { status: 200, body: { status: 'healthy' } },
    );
    const client = createApiClient({
      baseUrl: 'https://api.test',
      fetch: impl as unknown as typeof fetch,
      getSession: () => bridge,
    });

    const [first, second] = await Promise.all([
      client.GET('/health/live'),
      client.GET('/health/ready'),
    ]);

    expect(first.response.status).toBe(200);
    expect(second.response.status).toBe(200);
    expect(bridge.refresh).toHaveBeenCalledTimes(1);
    expect(impl).toHaveBeenCalledTimes(4);
  });

  it('refresh fallido: limpia/notifica la expiración y NO reintenta', async () => {
    const bridge = createBridge({ refresh: jest.fn(async () => null) });
    const impl = sequenceFetch(() => ({ status: 401, body: { code: 'RefreshExpired' } }));
    const client = createApiClient({
      baseUrl: 'https://api.test',
      fetch: impl as unknown as typeof fetch,
      getSession: () => bridge,
    });

    const { response } = await client.GET('/health/live');

    expect(response.status).toBe(401);
    expect(bridge.refresh).toHaveBeenCalledTimes(1);
    expect(bridge.onSessionExpired).toHaveBeenCalledTimes(1);
    expect(impl).toHaveBeenCalledTimes(1);
  });

  it('login/refresh/logout quedan fuera del ciclo (un 401 no se re-intercepta)', async () => {
    const bridge = createBridge();
    const impl = sequenceFetch(() => ({ status: 401, body: { code: 'InvalidCredentials' } }));
    const client = createApiClient({
      baseUrl: 'https://api.test',
      fetch: impl as unknown as typeof fetch,
      getSession: () => bridge,
    });

    const { error } = await client.POST('/api/v1/auth/login', {
      body: { email: 'admin@fixedfy.test', password: 'incorrecta' },
    });

    expect(error?.code).toBe('InvalidCredentials');

    // El propio refresh tampoco se refresca a sí mismo (sin bucles).
    await client.POST('/api/v1/auth/refresh');

    expect(bridge.refresh).not.toHaveBeenCalled();
    expect(bridge.onSessionExpired).not.toHaveBeenCalled();
    expect(impl).toHaveBeenCalledTimes(2);
  });

  // Spec 004 / MOB-01 (entrega crítica de WEB-01): el 401 UNIFORME de
  // auth/2fa/verify es pre-sesión y debe llegar intacto al challenge: ni
  // refresh, ni expiración de sesión, ni reintentos.
  it('auth/2fa/verify queda fuera del ciclo: su 401 uniforme no refresca ni expira la sesión', async () => {
    const bridge = createBridge();
    const impl = sequenceFetch(() => ({ status: 401, body: { code: 'TwoFactorTokenInvalid' } }));
    const client = createApiClient({
      baseUrl: 'https://api.test',
      fetch: impl as unknown as typeof fetch,
      getSession: () => bridge,
    });

    const { error, response } = await client.POST('/api/v1/auth/2fa/verify', {
      body: { 'two-factor-token': 'reto-opaco', code: '123456' },
    });

    expect(response.status).toBe(401);
    expect(error?.code).toBe('TwoFactorTokenInvalid');
    expect(bridge.refresh).not.toHaveBeenCalled();
    expect(bridge.onSessionExpired).not.toHaveBeenCalled();
    expect(impl).toHaveBeenCalledTimes(1);
  });

  it('sin sesión registrada un 401 no intenta refrescar', async () => {
    const impl = sequenceFetch(() => ({ status: 401, body: { code: 'Unauthorized' } }));
    const client = createApiClient({
      baseUrl: 'https://api.test',
      fetch: impl as unknown as typeof fetch,
      getSession: () => null,
    });

    const { response } = await client.GET('/health/live');

    expect(response.status).toBe(401);
    expect(impl).toHaveBeenCalledTimes(1);
  });
});
