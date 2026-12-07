/**
 * T6.2 — session-store: única puerta de sesión.
 *
 * Cubre el contrato completo (get/set/clear, copia defensiva,
 * getAccessToken/setAccessToken), la persistencia del adaptador inyectado (sin
 * Keychain real) y el refresco por `POST /api/v1/auth/refresh` con
 * `credentials: 'include'`, guardando el token rotado.
 *
 * `expo-secure-store` está mockeado globalmente en `jest.setup.ts`; además los
 * tests inyectan su propio adaptador en memoria.
 */
import { createApiClient } from '@/api-client';
import { createAuthApi } from '@/features/auth/auth-api';
import {
  createInMemorySessionStore,
  createMemorySecureStorage,
  registerSessionRefresher,
  resetSessionRefresher,
  SecureSessionStore,
  sessionStore,
  type SessionData,
} from '@/session-store';

const SESSION: SessionData = {
  accessToken: 'access-token-opaco',
  tenantId: 'tenant-abc',
  userId: 'user-1',
};

type FetchInput = RequestInfo | URL;

interface CapturedCall {
  url: string;
  credentials: string | undefined;
}

function captureFetch(calls: CapturedCall[], body: unknown): jest.Mock {
  return jest.fn(async (input: FetchInput, init?: RequestInit): Promise<Response> => {
    const request = input as Request;
    calls.push({
      url: typeof input === 'string' ? input : request.url,
      credentials: request.credentials ?? init?.credentials,
    });
    const payload = JSON.stringify(body);
    return {
      status: 200,
      ok: true,
      headers: new Headers({ 'content-type': 'application/json' }),
      text: async () => payload,
      json: async () => body,
    } as unknown as Response;
  });
}

describe('session-store', () => {
  const originalFetch = globalThis.fetch;

  afterEach(() => {
    globalThis.fetch = originalFetch;
    resetSessionRefresher();
  });

  it('inicial: sin sesión', async () => {
    const store = createInMemorySessionStore();
    await expect(store.get()).resolves.toBeNull();
  });

  it('set → get devuelve la sesión guardada', async () => {
    const store = createInMemorySessionStore();
    await store.set(SESSION);
    await expect(store.get()).resolves.toEqual(SESSION);
  });

  it('get devuelve copia defensiva (mutarla no afecta al store)', async () => {
    const store = createInMemorySessionStore();
    await store.set(SESSION);
    const fetched = await store.get();
    expect(fetched).not.toBeNull();
    (fetched as SessionData).accessToken = 'mutado';
    await expect(store.get()).resolves.toEqual(SESSION);
  });

  it('clear → null', async () => {
    const store = createInMemorySessionStore();
    await store.set(SESSION);
    await store.clear();
    await expect(store.get()).resolves.toBeNull();
  });

  it('set sucesivo reemplaza la sesión anterior', async () => {
    const store = createInMemorySessionStore();
    await store.set(SESSION);
    await store.set({ ...SESSION, accessToken: 'rotado' });
    await expect(store.get()).resolves.toMatchObject({ accessToken: 'rotado' });
  });

  it('getAccessToken/setAccessToken conservan tenant y usuario', async () => {
    const store = createInMemorySessionStore();
    await store.set(SESSION);
    await expect(store.getAccessToken()).resolves.toBe(SESSION.accessToken);

    await store.setAccessToken('token-rotado');
    await expect(store.getAccessToken()).resolves.toBe('token-rotado');
    await expect(store.get()).resolves.toEqual({
      accessToken: 'token-rotado',
      tenantId: SESSION.tenantId,
      userId: SESSION.userId,
    });
  });

  it('persiste solo el access token entre instancias (adaptador inyectado)', async () => {
    const storage = createMemorySecureStorage();
    const first = new SecureSessionStore({ storage });
    await first.set(SESSION);

    const second = new SecureSessionStore({ storage });
    await expect(second.getAccessToken()).resolves.toBe(SESSION.accessToken);
    // Por diseño (design.md §9) tenant/user no se persisten: se reponen al
    // decodificar el token del refresh silencioso.
    await expect(second.get()).resolves.toEqual({
      accessToken: SESSION.accessToken,
      tenantId: null,
      userId: null,
    });
  });

  it('el singleton exportado arranca limpio o con sesión null', async () => {
    await sessionStore.clear();
    await expect(sessionStore.get()).resolves.toBeNull();
  });

  it('SessionStore_Refresh_CallsEndpoint: POST /refresh con cookie y guarda el token', async () => {
    const calls: CapturedCall[] = [];
    const fetchMock = captureFetch(calls, { 'access-token': 'token-nuevo', 'expires-in': 900 });
    globalThis.fetch = fetchMock as unknown as typeof fetch;

    const authApi = createAuthApi(createApiClient({ baseUrl: 'https://api.test' }));
    registerSessionRefresher(async () => {
      const tokens = await authApi.refresh();
      return tokens.accessToken;
    });

    const store = createInMemorySessionStore();
    await store.set(SESSION);

    await expect(store.refresh()).resolves.toBe('token-nuevo');

    expect(calls).toHaveLength(1);
    expect(calls[0]?.url).toBe('https://api.test/api/v1/auth/refresh');
    expect(calls[0]?.credentials).toBe('include');
    await expect(store.getAccessToken()).resolves.toBe('token-nuevo');
    await expect(store.get()).resolves.toMatchObject({ accessToken: 'token-nuevo' });
  });

  it('refresh sin refresher registrado devuelve null sin lanzar', async () => {
    const store = createInMemorySessionStore();
    await expect(store.refresh()).resolves.toBeNull();
  });

  it('refresh fallido limpia la sesión y devuelve null', async () => {
    registerSessionRefresher(async () => null);
    const store = createInMemorySessionStore();
    await store.set(SESSION);

    await expect(store.refresh()).resolves.toBeNull();
    await expect(store.get()).resolves.toBeNull();
  });
});
