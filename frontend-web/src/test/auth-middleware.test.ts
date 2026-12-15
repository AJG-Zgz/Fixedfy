import { describe, expect, it, vi } from 'vitest';
import type { ApiFetch } from '../api-client';
import { createSessionFetch } from '../features/auth/api/auth-middleware';
import type { AuthSessionBridge } from '../features/auth/auth-session';

/**
 * Middleware de sesión (tarea 5.2 + gate H6/US-6 de spec 003 + gate 2FA US-3 de
 * spec 004): Bearer en memoria, un ÚNICO refresh ante 401 de ruta protegida y
 * reintento; sin bucles en login/verify/refresh/logout; detección transversal de
 * los dos `403` de gate con matrices de exención distintas (S-01).
 */
function request(path: string, init?: RequestInit): Request {
  return new Request(`http://api.test${path}`, init);
}

function createBridge(overrides: Partial<AuthSessionBridge> = {}): AuthSessionBridge {
  return {
    getAccessToken: () => 'access-viejo',
    refresh: () => Promise.resolve('access-nuevo'),
    onSessionExpired: () => undefined,
    onPasswordChangeRequired: () => undefined,
    onTwoFactorRequired: () => undefined,
    ...overrides,
  };
}

function problemResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/problem+json' },
  });
}

describe('auth-middleware (tarea 5.2)', () => {
  it('adjunta Authorization: Bearer del token en memoria', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(new Response(null, { status: 200 })),
    );
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge(),
    });

    await fetchImpl(request('/api/v1/tickets'));

    const sent = baseFetch.mock.calls[0]?.[0];
    expect(sent?.headers.get('authorization')).toBe('Bearer access-viejo');
  });

  it('ante 401 de ruta protegida refresca UNA vez y reintenta con el token nuevo', async () => {
    let call = 0;
    const baseFetch = vi.fn<ApiFetch>(() => {
      call += 1;
      return Promise.resolve(new Response(null, { status: call === 1 ? 401 : 200 }));
    });
    const refresh = vi.fn(() => Promise.resolve('access-rotado'));
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ refresh }),
    });

    const response = await fetchImpl(request('/api/v1/tickets'));

    expect(response.status).toBe(200);
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(baseFetch).toHaveBeenCalledTimes(2);
    const retried = baseFetch.mock.calls[1]?.[0];
    expect(retried?.headers.get('authorization')).toBe('Bearer access-rotado');
  });

  it('peticiones concurrentes con 401 comparten un solo refresh (single-flight)', async () => {
    let call = 0;
    const baseFetch = vi.fn<ApiFetch>(() => {
      call += 1;
      return Promise.resolve(new Response(null, { status: call <= 2 ? 401 : 200 }));
    });
    const refresh = vi.fn(async () => {
      await Promise.resolve();
      return 'access-rotado';
    });
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ refresh }),
    });

    const responses = await Promise.all([
      fetchImpl(request('/api/v1/tickets')),
      fetchImpl(request('/api/v1/users')),
    ]);

    expect(responses.map((response) => response.status)).toEqual([200, 200]);
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(baseFetch).toHaveBeenCalledTimes(4);
  });

  it('reintenta una sola vez: un 401 en el reintento no dispara otro refresh', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(new Response(null, { status: 401 })),
    );
    const refresh = vi.fn(() => Promise.resolve('access-rotado'));
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ refresh }),
    });

    const response = await fetchImpl(request('/api/v1/tickets'));

    expect(response.status).toBe(401);
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(baseFetch).toHaveBeenCalledTimes(2);
  });

  it('si el refresh falla limpia/notifica la sesión y devuelve el 401 original', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(new Response(null, { status: 401 })),
    );
    const refresh = vi.fn(() => Promise.resolve(null));
    const onSessionExpired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ refresh, onSessionExpired }),
    });

    const response = await fetchImpl(request('/api/v1/tickets'));

    expect(response.status).toBe(401);
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(onSessionExpired).toHaveBeenCalledTimes(1);
    expect(baseFetch).toHaveBeenCalledTimes(1);
  });

  it.each([
    '/api/v1/auth/login',
    '/api/v1/auth/2fa/verify',
    '/api/v1/auth/refresh',
    '/api/v1/auth/logout',
    '/api/v1/auth/login/',
  ])(
    'no refresca ni reintenta en %s (anti-bucle)',
    async (path) => {
      const baseFetch = vi.fn<ApiFetch>(() =>
        Promise.resolve(new Response(null, { status: 401 })),
      );
      const refresh = vi.fn(() => Promise.resolve('access-rotado'));
      const onSessionExpired = vi.fn();
      const fetchImpl = createSessionFetch({
        baseFetch,
        getSession: () => createBridge({ refresh, onSessionExpired }),
      });

      const response = await fetchImpl(request(path, { method: 'POST' }));

      expect(response.status).toBe(401);
      expect(refresh).not.toHaveBeenCalled();
      expect(onSessionExpired).not.toHaveBeenCalled();
      expect(baseFetch).toHaveBeenCalledTimes(1);
    },
  );

  it('conserva el cuerpo al reintentar un POST protegido', async () => {
    let call = 0;
    const bodies: string[] = [];
    const baseFetch = vi.fn<ApiFetch>(async (sent) => {
      call += 1;
      bodies.push(await sent.text());
      return new Response(null, { status: call === 1 ? 401 : 201 });
    });
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge(),
    });

    const response = await fetchImpl(
      request('/api/v1/tickets', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ title: 'fuga' }),
      }),
    );

    expect(response.status).toBe(201);
    expect(bodies[1]).toBe('{"title":"fuga"}');
  });

  it('sin sesión registrada no intenta refrescar', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(new Response(null, { status: 401 })),
    );
    const fetchImpl = createSessionFetch({ baseFetch, getSession: () => null });

    const response = await fetchImpl(request('/api/v1/tickets'));

    expect(response.status).toBe(401);
    expect(baseFetch).toHaveBeenCalledTimes(1);
  });

  // --- spec 003 (T7): detección transversal del gate PasswordChangeRequired ---

  it('un 403 PasswordChangeRequired de ruta protegida notifica el gate y no refresca', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(403, { code: 'PasswordChangeRequired' })),
    );
    const refresh = vi.fn(() => Promise.resolve('access-nuevo'));
    const onPasswordChangeRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ refresh, onPasswordChangeRequired }),
    });

    const response = await fetchImpl(request('/api/v1/users'));

    expect(response.status).toBe(403);
    expect(onPasswordChangeRequired).toHaveBeenCalledTimes(1);
    expect(refresh).not.toHaveBeenCalled();
    // El cuerpo queda intacto para el consumidor (openapi-fetch lo lee después).
    await expect(response.json()).resolves.toMatchObject({ code: 'PasswordChangeRequired' });
  });

  it('un 403 con otro código (Forbidden) no activa el gate', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(403, { code: 'Forbidden' })),
    );
    const onPasswordChangeRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onPasswordChangeRequired }),
    });

    const response = await fetchImpl(request('/api/v1/users'));

    expect(response.status).toBe(403);
    expect(onPasswordChangeRequired).not.toHaveBeenCalled();
  });

  it('un 403 sin JSON (proxy/WAF) no rompe ni activa el gate', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(new Response('Forbidden', { status: 403 })),
    );
    const onPasswordChangeRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onPasswordChangeRequired }),
    });

    const response = await fetchImpl(request('/api/v1/users'));

    expect(response.status).toBe(403);
    expect(onPasswordChangeRequired).not.toHaveBeenCalled();
  });

  it.each([
    '/api/v1/auth/login',
    '/api/v1/auth/refresh',
    '/api/v1/auth/logout',
    '/api/v1/me/change-password',
  ])('el gate NO se notifica desde la ruta exenta %s', async (path) => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(403, { code: 'PasswordChangeRequired' })),
    );
    const onPasswordChangeRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onPasswordChangeRequired }),
    });

    const response = await fetchImpl(request(path, { method: 'POST' }));

    expect(response.status).toBe(403);
    expect(onPasswordChangeRequired).not.toHaveBeenCalled();
  });

  it('detecta el gate también en la respuesta del reintento post-refresh', async () => {
    let call = 0;
    const baseFetch = vi.fn<ApiFetch>(() => {
      call += 1;
      return Promise.resolve(
        call === 1
          ? new Response(null, { status: 401 })
          : problemResponse(403, { code: 'PasswordChangeRequired' }),
      );
    });
    const onPasswordChangeRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onPasswordChangeRequired }),
    });

    const response = await fetchImpl(request('/api/v1/users'));

    expect(response.status).toBe(403);
    expect(baseFetch).toHaveBeenCalledTimes(2);
    expect(onPasswordChangeRequired).toHaveBeenCalledTimes(1);
  });

  // --- spec 004 (WEB-01): detección transversal del gate 403 TwoFactorRequired ---

  it('un 403 TwoFactorRequired de ruta protegida notifica el gate 2FA y no refresca', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(403, { code: 'TwoFactorRequired' })),
    );
    const refresh = vi.fn(() => Promise.resolve('access-nuevo'));
    const onTwoFactorRequired = vi.fn();
    const onPasswordChangeRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ refresh, onTwoFactorRequired, onPasswordChangeRequired }),
    });

    const response = await fetchImpl(request('/api/v1/users'));

    expect(response.status).toBe(403);
    expect(onTwoFactorRequired).toHaveBeenCalledTimes(1);
    expect(onPasswordChangeRequired).not.toHaveBeenCalled();
    expect(refresh).not.toHaveBeenCalled();
    // El cuerpo queda intacto para el consumidor (openapi-fetch lo lee después).
    await expect(response.json()).resolves.toMatchObject({ code: 'TwoFactorRequired' });
  });

  it('el 403 TwoFactorRequired en ruta exenta de password-gate NO notifica el de contraseña', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(403, { code: 'TwoFactorRequired' })),
    );
    const onTwoFactorRequired = vi.fn();
    const onPasswordChangeRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onTwoFactorRequired, onPasswordChangeRequired }),
    });

    await fetchImpl(request('/api/v1/users'));

    expect(onTwoFactorRequired).toHaveBeenCalledTimes(1);
    expect(onPasswordChangeRequired).not.toHaveBeenCalled();
  });

  it.each([
    '/api/v1/auth/login',
    '/api/v1/auth/2fa/verify',
    '/api/v1/auth/refresh',
    '/api/v1/auth/logout',
    '/api/v1/me/change-password',
    '/api/v1/me/2fa/setup',
    '/api/v1/me/2fa/activate',
    '/api/v1/me/2fa/recovery-codes/regenerate',
    '/api/v1/me/2fa/disable',
    '/api/v1/me/export',
    '/api/v1/me',
  ])('el gate 2FA NO se notifica desde la ruta exenta %s (matriz S-01)', async (path) => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(403, { code: 'TwoFactorRequired' })),
    );
    const onTwoFactorRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onTwoFactorRequired }),
    });

    const response = await fetchImpl(request(path, { method: 'POST' }));

    expect(response.status).toBe(403);
    expect(onTwoFactorRequired).not.toHaveBeenCalled();
  });

  it('export/me SÍ vigilan el gate de contraseña (exentos solo del de 2FA, S-01)', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(403, { code: 'PasswordChangeRequired' })),
    );
    const onPasswordChangeRequired = vi.fn();
    const onTwoFactorRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onPasswordChangeRequired, onTwoFactorRequired }),
    });

    await fetchImpl(request('/api/v1/me/export'));
    await fetchImpl(request('/api/v1/me', { method: 'DELETE' }));

    expect(onPasswordChangeRequired).toHaveBeenCalledTimes(2);
    expect(onTwoFactorRequired).not.toHaveBeenCalled();
  });

  it('detecta el gate 2FA también en la respuesta del reintento post-refresh', async () => {
    let call = 0;
    const baseFetch = vi.fn<ApiFetch>(() => {
      call += 1;
      return Promise.resolve(
        call === 1
          ? new Response(null, { status: 401 })
          : problemResponse(403, { code: 'TwoFactorRequired' }),
      );
    });
    const onTwoFactorRequired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ onTwoFactorRequired }),
    });

    const response = await fetchImpl(request('/api/v1/users'));

    expect(response.status).toBe(403);
    expect(onTwoFactorRequired).toHaveBeenCalledTimes(1);
  });

  it('el 401 de auth/2fa/verify no dispara refresh ni expira la sesión (pre-sesión)', async () => {
    const baseFetch = vi.fn<ApiFetch>(() =>
      Promise.resolve(problemResponse(401, { code: 'TwoFactorTokenInvalid' })),
    );
    const refresh = vi.fn(() => Promise.resolve('access-nuevo'));
    const onSessionExpired = vi.fn();
    const fetchImpl = createSessionFetch({
      baseFetch,
      getSession: () => createBridge({ refresh, onSessionExpired }),
    });

    const response = await fetchImpl(
      request('/api/v1/auth/2fa/verify', { method: 'POST' }),
    );

    expect(response.status).toBe(401);
    expect(refresh).not.toHaveBeenCalled();
    expect(onSessionExpired).not.toHaveBeenCalled();
    expect(baseFetch).toHaveBeenCalledTimes(1);
  });
});
