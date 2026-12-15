/**
 * MOB-01 (spec 004 US-2) — flujo completo del challenge de login 2FA SIN red:
 *  1. `auth-api` sobre el cliente generado: discriminación del 200 de login
 *     (`two-factor-token` ⇒ desafío sin sesión), forma del body de verify y
 *     mapeo de errores BE-04 (400/401 uniforme/403 Locked/429 + Retry-After).
 *  2. Flujo de punta a punta con la composición real (auth-service +
 *     session-store + SecureStore mockeado en jest.setup): login → challenge →
 *     verify → sesión establecida, y el desafío NUNCA se persiste.
 *
 * NB: el gate MOB-S10 veta importar `expo-secure-store` fuera de
 * `src/session-store/**`; aquí se accede al mock de jest.setup con
 * `jest.requireMock` (literal de string, no import).
 */
import { fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import React from 'react';

import { createApiClient } from '@/api-client';
import { createAuthApi } from '@/features/auth/auth-api';
import { AuthApiError } from '@/features/auth/auth-errors';
import { sessionStore } from '@/session-store';
import { i18n } from '@/i18n';
import { LoginScreen } from '@/screens/login-screen';

jest.setTimeout(30000);

const CHALLENGE_TOKEN = '2fa-reto-opaco';
const ACCESS_TOKEN = 'jwt-2fa-Completo';

interface SecureStoreMock {
  setItemAsync: jest.Mock;
  getItemAsync: jest.Mock;
  deleteItemAsync: jest.Mock;
}

const secureStore = jest.requireMock('expo-secure-store') as SecureStoreMock;

/** Path sin `URL` (mismo criterio defensivo que `api-client/client.ts`). */
function pathOf(url: string): string {
  const withoutOrigin = url.replace(/^[a-z][a-z0-9+.-]*:\/\/[^/]+/iu, '');
  return withoutOrigin.split(/[?#]/u)[0] ?? '';
}

type Stub = { status: number; body: unknown; headers?: Record<string, string> };

function jsonStub({ status, body, headers = {} }: Stub): Response {
  const payload = JSON.stringify(body);
  return {
    status,
    ok: status >= 200 && status < 300,
    headers: new Headers({ 'content-type': 'application/json', ...headers }),
    text: async () => payload,
    json: async () => body,
  } as unknown as Response;
}

/** Cliente con fetch inyectado que enruta por path y captura Request por URL. */
interface CapturedCall {
  url: string;
  body?: unknown;
}

function stubbedClient(routes: Record<string, Stub>) {
  const calls: CapturedCall[] = [];
  const client = createApiClient({
    baseUrl: 'https://api.test',
    fetch: async (request: Request) => {
      const url = pathOf(request.url);
      let body: unknown;
      try {
        body = JSON.parse((await request.text()) || 'null');
      } catch {
        body = undefined;
      }
      calls.push({ url, body });
      const route = routes[url];
      if (route === undefined) {
        throw new Error(`ruta no stubbeada: ${url}`);
      }
      return jsonStub(route);
    },
  });
  return { api: createAuthApi(client), calls };
}

describe('auth-api — login con 2FA (spec 004 US-2)', () => {
  it('200 con two-factor-token ⇒ desafío sin sesión (discriminador por presencia)', async () => {
    const { api } = stubbedClient({
      '/api/v1/auth/login': {
        status: 200,
        body: { 'two-factor-required': true, 'two-factor-token': CHALLENGE_TOKEN, 'expires-in': 300 },
      },
    });

    const result = await api.login({ email: 'a@b.test', password: 'x' });
    expect(result).toEqual({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: CHALLENGE_TOKEN, expiresIn: 300 },
    });
    expect('tokens' in result).toBe(false);
  });

  it('desafío sin expires-in cae al TTL del contrato (300 s), no a infinito', async () => {
    const { api } = stubbedClient({
      '/api/v1/auth/login': {
        status: 200,
        body: { 'two-factor-required': true, 'two-factor-token': CHALLENGE_TOKEN },
      },
    });

    const result = await api.login({ email: 'a@b.test', password: 'x' });
    expect(result.kind === 'two-factor-challenge' && result.challenge.expiresIn).toBe(300);
  });

  it('200 normal ⇒ sesión (regresión del flujo 002)', async () => {
    const { api } = stubbedClient({
      '/api/v1/auth/login': { status: 200, body: { 'access-token': ACCESS_TOKEN, 'expires-in': 900 } },
    });

    const result = await api.login({ email: 'a@b.test', password: 'x' });
    expect(result).toEqual({ kind: 'session', tokens: { accessToken: ACCESS_TOKEN, expiresIn: 900 } });
  });
});

describe('auth-api — POST /auth/2fa/verify (contrato BE-04)', () => {
  it('envía two-factor-token + code y devuelve la sesión con el cuerpo idéntico al login', async () => {
    const { api, calls } = stubbedClient({
      '/api/v1/auth/2fa/verify': { status: 200, body: { 'access-token': ACCESS_TOKEN, 'expires-in': 900 } },
    });

    const tokens = await api.verifyTwoFactor(CHALLENGE_TOKEN, 'ABCDE-FGHIJ');
    expect(tokens).toEqual({ accessToken: ACCESS_TOKEN, expiresIn: 900 });
    expect(calls[0]?.url).toBe('/api/v1/auth/2fa/verify');
    expect(calls[0]?.body).toEqual({ 'two-factor-token': CHALLENGE_TOKEN, code: 'ABCDE-FGHIJ' });
  });

  it('400 TwoFactorCodeInvalid se propaga con su código estable', async () => {
    const { api } = stubbedClient({
      '/api/v1/auth/2fa/verify': { status: 400, body: { code: 'TwoFactorCodeInvalid', title: 'Bad Request' } },
    });

    await expect(api.verifyTwoFactor(CHALLENGE_TOKEN, '000000')).rejects.toMatchObject({
      code: 'TwoFactorCodeInvalid',
      status: 400,
    });
  });

  it('401 uniforme TwoFactorTokenInvalid (usado/desconocido/expirado) viaja intacto', async () => {
    const { api } = stubbedClient({
      '/api/v1/auth/2fa/verify': { status: 401, body: { code: 'TwoFactorTokenInvalid' } },
    });

    const error = await api.verifyTwoFactor(CHALLENGE_TOKEN, '123456').catch((e: unknown) => e);
    expect(error).toBeInstanceOf(AuthApiError);
    expect((error as AuthApiError).code).toBe('TwoFactorTokenInvalid');
    expect((error as AuthApiError).status).toBe(401);
  });

  it('403 TwoFactorLocked se propaga', async () => {
    const { api } = stubbedClient({
      '/api/v1/auth/2fa/verify': { status: 403, body: { code: 'TwoFactorLocked' } },
    });

    await expect(api.verifyTwoFactor(CHALLENGE_TOKEN, '123456')).rejects.toMatchObject({
      code: 'TwoFactorLocked',
      status: 403,
    });
  });

  it('429 con cabecera Retry-After se traduce a retryAfterSeconds', async () => {
    const { api } = stubbedClient({
      '/api/v1/auth/2fa/verify': {
        status: 429,
        body: { code: 'RateLimitExceeded' },
        headers: { 'Retry-After': '45' },
      },
    });

    const error = await api.verifyTwoFactor(CHALLENGE_TOKEN, '123456').catch((e: unknown) => e);
    expect(error).toBeInstanceOf(AuthApiError);
    expect((error as AuthApiError).status).toBe(429);
    expect((error as AuthApiError).retryAfterSeconds).toBe(45);
  });
});

/**
 * Flujo de punta a punta con la composición REAL (auth-service + session-store
 * + api-client). `expo-secure-store` está mockeado en memoria (jest.setup).
 */
describe('flujo login → challenge → sesión (espec 004, sin persistir el desafío)', () => {
  const originalFetch = globalThis.fetch;

  beforeEach(async () => {
    await i18n.changeLanguage('es');
    await sessionStore.clear();
    secureStore.setItemAsync.mockClear();
  });

  afterEach(() => {
    globalThis.fetch = originalFetch;
  });

  it('login 2FA no crea sesión ni persiste el reto; verify éxito asienta la sesión igual que un login normal', async () => {
    const urls: string[] = [];
    globalThis.fetch = jest.fn(async (input: Request | string) => {
      const request = typeof input === 'string' ? null : input;
      const url = request?.url ?? String(input);
      urls.push(url);
      if (url.includes('/api/v1/auth/login')) {
        return jsonStub({
          status: 200,
          body: { 'two-factor-required': true, 'two-factor-token': CHALLENGE_TOKEN, 'expires-in': 300 },
        });
      }
      if (url.includes('/api/v1/auth/2fa/verify')) {
        return jsonStub({ status: 200, body: { 'access-token': ACCESS_TOKEN, 'expires-in': 900 } });
      }
      throw new Error(`fetch inesperado: ${url}`);
    }) as unknown as typeof fetch;

    const onSuccess = jest.fn();
    await render(<LoginScreen onSuccess={onSuccess} />);

    await fireEvent.changeText(screen.getByTestId('login-email'), 'admin@fixedfy.test');
    await fireEvent.changeText(screen.getByTestId('login-password'), 'Admin123!');
    await fireEvent.press(screen.getByTestId('login-submit'));

    // Rama two-factor-required: pantalla de challenge en el flujo de login.
    expect(await screen.findByTestId('two-factor-challenge-screen')).toBeTruthy();
    // CRÍTICO (H-05): el desafío NO se persiste — ni en memoria del store ni en
    // SecureStore — y no se ha llamado a /auth/refresh (pre-sesión).
    await expect(sessionStore.get()).resolves.toBeNull();
    expect(secureStore.setItemAsync).not.toHaveBeenCalled();
    expect(urls.some((url) => url.includes('/auth/refresh'))).toBe(false);

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    await waitFor(() => {
      expect(onSuccess).toHaveBeenCalledTimes(1);
    });
    // Sesión idéntica a un login normal: access token en session-store
    // (única puerta, vía SecureStore mock) y nada más en el transporte.
    await expect(sessionStore.getAccessToken()).resolves.toBe(ACCESS_TOKEN);
    expect(secureStore.setItemAsync).toHaveBeenCalledTimes(1);
    expect(secureStore.setItemAsync).toHaveBeenCalledWith(
      'fixedfy.session.access-token',
      ACCESS_TOKEN,
    );
    // El token del desafío jamás apareció como valor persistido.
    const persistedValues = secureStore.setItemAsync.mock.calls.map((call) => call[1]);
    expect(persistedValues).not.toContain(CHALLENGE_TOKEN);
    expect(urls.filter((url) => url.includes('/auth/2fa/verify'))).toHaveLength(1);
    expect(urls.filter((url) => url.includes('/auth/login'))).toHaveLength(1);
  });

  it('verify con 401 uniforme no crea sesión, no borra nada ni dispara el refresh', async () => {
    globalThis.fetch = jest.fn(async (input: Request | string) => {
      const url = typeof input === 'string' ? input : input.url;
      if (url.includes('/api/v1/auth/login')) {
        return jsonStub({
          status: 200,
          body: { 'two-factor-required': true, 'two-factor-token': CHALLENGE_TOKEN, 'expires-in': 300 },
        });
      }
      return jsonStub({ status: 401, body: { code: 'TwoFactorTokenInvalid' } });
    }) as unknown as typeof fetch;

    const onSuccess = jest.fn();
    await render(<LoginScreen onSuccess={onSuccess} />);

    await fireEvent.changeText(screen.getByTestId('login-email'), 'admin@fixedfy.test');
    await fireEvent.changeText(screen.getByTestId('login-password'), 'Admin123!');
    await fireEvent.press(screen.getByTestId('login-submit'));
    await screen.findByTestId('two-factor-challenge-screen');

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    // 401 uniforme → desafío muerto (mensaje único), sin sesión y SIN ciclo refresh.
    expect(await screen.findByTestId('two-factor-dead-alert')).toBeTruthy();
    expect(onSuccess).not.toHaveBeenCalled();
    await expect(sessionStore.get()).resolves.toBeNull();
    expect(secureStore.setItemAsync).not.toHaveBeenCalled();
    const calledUrls = (globalThis.fetch as jest.Mock).mock.calls.map(([input]) =>
      typeof input === 'string' ? input : (input as Request).url,
    );
    expect(calledUrls.some((url: string) => url.includes('/auth/refresh'))).toBe(false);
    expect(calledUrls.filter((url: string) => url.includes('/auth/2fa/verify'))).toHaveLength(1);
  });
});
