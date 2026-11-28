/**
 * T8.2 — session-store: única puerta de sesión (inicial, set, clear).
 * En 001 la implementación es en memoria (ver comentario del módulo);
 * estos tests definen el contrato que deberá respetar la implementación
 * con expo-secure-store en spec 002.
 */
import {
  createInMemorySessionStore,
  sessionStore,
  type SessionData,
} from '@/session-store';

const SESSION: SessionData = {
  accessToken: 'access-token-opaco',
  refreshToken: 'refresh-token-opaco',
  tenantId: 'tenant-abc',
  userId: 'user-1',
};

describe('session-store', () => {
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
    await store.set({ ...SESSION, accessToken: 'rotdo' });
    await expect(store.get()).resolves.toMatchObject({ accessToken: 'rotdo' });
  });

  it('el singleton exportado arranca limpio o con sesión null', async () => {
    await sessionStore.clear();
    await expect(sessionStore.get()).resolves.toBeNull();
  });
});
