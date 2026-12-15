import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { createAuthApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';

/**
 * Capa API auth (tarea 5.1): wrappers tipados sobre openapi-fetch, credenciales
 * incluidas para la cookie httpOnly y traducción del ProblemDetails a
 * `AuthApiError` (código estable + retry-after sin PII).
 */
function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

function problemResponse(
  status: number,
  body: unknown,
  headers: Record<string, string> = {},
): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/problem+json', ...headers },
  });
}

function createApiWith(fetchImpl: ApiFetch) {
  const fetchMock = vi.fn<ApiFetch>(fetchImpl);
  const client = createApiClient('http://api.test', fetchMock, { credentials: 'include' });
  return { api: createAuthApi(client), fetchMock };
}

describe('auth-api (tarea 5.1)', () => {
  it('login envía email/password con credenciales y devuelve la sesión kebab-case', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { 'access-token': 'jwt-1', 'expires-in': 900 })),
    );

    const result = await api.login({ email: 'admin@fixedfy.test', password: 'Admin123!' });

    expect(result).toEqual({
      kind: 'session',
      tokens: {
        accessToken: 'jwt-1',
        expiresIn: 900,
        // 003 §5: campo aditivo; ausente (proxy antiguo) ⇒ gate cerrado por defecto.
        passwordChangeRequired: false,
      },
    });
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/auth/login');
    expect(request?.method).toBe('POST');
    // La cookie refreshToken (httpOnly) solo viaja con credentials: include.
    expect(request?.credentials).toBe('include');
    await expect(request?.clone().json()).resolves.toEqual({
      email: 'admin@fixedfy.test',
      password: 'Admin123!',
    });
  });

  it('refresh no envía cuerpo y usa la cookie', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { 'access-token': 'jwt-2', 'expires-in': 900 })),
    );

    await expect(api.refresh()).resolves.toEqual({
      accessToken: 'jwt-2',
      expiresIn: 900,
      passwordChangeRequired: false,
    });

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/auth/refresh');
    expect(request?.method).toBe('POST');
    expect(request?.credentials).toBe('include');
    await expect(request?.clone().text()).resolves.toBe('');
  });

  it('logout propaga all=true por query y acepta 204', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    );

    await expect(api.logout(true)).resolves.toBeUndefined();

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/auth/logout?all=true');
    expect(request?.method).toBe('POST');
  });

  it('mapea 401 InvalidCredentials a AuthApiError con código estable', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        problemResponse(401, { code: 'InvalidCredentials', detail: 'Credenciales inválidas' }),
      ),
    );

    const error: unknown = await api
      .login({ email: 'admin@fixedfy.test', password: 'mala' })
      .catch((cause: unknown) => cause);

    expect(error).toBeInstanceOf(AuthApiError);
    expect(error).toMatchObject({ code: 'InvalidCredentials', status: 401 });
  });

  it('AccountLocked expone retry-after-seconds del body', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        problemResponse(403, { code: 'AccountLocked', 'retry-after-seconds': 900 }),
      ),
    );

    const error: unknown = await api
      .login({ email: 'admin@fixedfy.test', password: 'mala' })
      .catch((cause: unknown) => cause);

    expect(error).toMatchObject({
      code: 'AccountLocked',
      status: 403,
      retryAfterSeconds: 900,
    });
  });

  it('RateLimitExceeded usa la cabecera Retry-After', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        problemResponse(429, { code: 'RateLimitExceeded' }, { 'Retry-After': '120' }),
      ),
    );

    const error: unknown = await api
      .login({ email: 'admin@fixedfy.test', password: 'mala' })
      .catch((cause: unknown) => cause);

    expect(error).toMatchObject({
      code: 'RateLimitExceeded',
      status: 429,
      retryAfterSeconds: 120,
    });
  });

  it('un fallo de red se normaliza a NetworkError sin filtrar detalles', async () => {
    const { api } = createApiWith((): Promise<Response> => {
      throw new TypeError('fetch failed: https://secreto.test?token=abc');
    });

    const error: unknown = await api.refresh().catch((cause: unknown) => cause);

    expect(error).toBeInstanceOf(Error);
    expect(error).toMatchObject({ code: 'NetworkError', status: 0 });
    if (error instanceof Error) {
      expect(error.message).not.toContain('secreto');
    }
  });

  it('un 200 sin access-token no produce una sesión inválida', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { 'expires-in': 900 })),
    );

    const error: unknown = await api.refresh().catch((cause: unknown) => cause);

    expect(error).toMatchObject({ code: 'Unknown', status: 200 });
  });

  it('un error no JSON (WAF/proxy) usa el código de fallback por status', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        new Response('Bad Gateway', { status: 401, headers: { 'content-type': 'text/plain' } }),
      ),
    );

    const error: unknown = await api.refresh().catch((cause: unknown) => cause);

    expect(error).toMatchObject({ code: 'InvalidCredentials', status: 401 });
  });

  it('logout propaga el ProblemDetails de error', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(401, { code: 'InvalidCredentials' })),
    );

    const error: unknown = await api.logout().catch((cause: unknown) => cause);

    expect(error).toMatchObject({ code: 'InvalidCredentials', status: 401 });
  });

  // --- spec 003 (T7): password-change-required y cambio de contraseña propio ---

  it('login propaga password-change-required=true del kebab-case', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(200, {
          'access-token': 'jwt-1',
          'expires-in': 900,
          'password-change-required': true,
        }),
      ),
    );

    const result = await api.login({ email: 'invited@acme.test', password: 'Temporal9$' });
    expect(result.kind === 'session' && result.tokens.passwordChangeRequired).toBe(true);
  });

  // --- spec 004 (WEB-01): login en dos pasos y verify del challenge ---

  it('login con two-factor-token devuelve el desafío SIN sesión (US-2)', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(200, {
          'two-factor-required': true,
          'two-factor-token': 'chal-opaco',
          'expires-in': 300,
        }),
      ),
    );

    const result = await api.login({ email: 'admin@fixedfy.test', password: 'Admin123!' });

    expect(result).toEqual({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-opaco', expiresIn: 300 },
    });
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/auth/login');
  });

  it('un desafío sin expires-in numérico aplica el TTL de contrato (300 s)', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(200, { 'two-factor-required': true, 'two-factor-token': 'chal-2' }),
      ),
    );

    const result = await api.login({ email: 'a@b.test', password: 'x' });
    expect(result.kind === 'two-factor-challenge' && result.challenge.expiresIn).toBe(300);
  });

  it('verifyTwoFactor envía token+code kebab-case y devuelve la sesión completa', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(200, {
          'access-token': 'jwt-post-2fa',
          'expires-in': 900,
          'password-change-required': false,
          'two-factor-required': false,
        }),
      ),
    );

    const tokens = await api.verifyTwoFactor('chal-opaco', '123456');

    expect(tokens).toEqual({
      accessToken: 'jwt-post-2fa',
      expiresIn: 900,
      passwordChangeRequired: false,
    });
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/auth/2fa/verify');
    expect(request?.credentials).toBe('include');
    await expect(request?.clone().json()).resolves.toEqual({
      'two-factor-token': 'chal-opaco',
      code: '123456',
    });
  });

  it('verify con 401 TwoFactorTokenInvalid propaga el código uniforme', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(401, { code: 'TwoFactorTokenInvalid' })),
    );

    const error: unknown = await api
      .verifyTwoFactor('chal-usado', '123456')
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'TwoFactorTokenInvalid', status: 401 });
  });

  it('verify con 403 TwoFactorLocked y 429 con Retry-After se normalizan', async () => {
    const locked = createApiWith(() =>
      Promise.resolve(problemResponse(403, { code: 'TwoFactorLocked' })),
    );
    await expect(locked.api.verifyTwoFactor('c', '1')).rejects.toMatchObject({
      code: 'TwoFactorLocked',
      status: 403,
    });

    const limited = createApiWith(() =>
      Promise.resolve(problemResponse(429, { code: 'RateLimitExceeded' }, { 'Retry-After': '45' })),
    );
    await expect(limited.api.verifyTwoFactor('c', '1')).rejects.toMatchObject({
      code: 'RateLimitExceeded',
      retryAfterSeconds: 45,
    });
  });

  it('changeOwnPassword envía current-password/new-password y acepta 204', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    );

    await expect(api.changeOwnPassword('Temporal9$', 'NuevaClave!2')).resolves.toBeUndefined();

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/me/change-password');
    expect(request?.method).toBe('POST');
    expect(request?.credentials).toBe('include');
    await expect(request?.clone().json()).resolves.toEqual({
      'current-password': 'Temporal9$',
      'new-password': 'NuevaClave!2',
    });
  });

  it('changeOwnPassword mapea el 429 con Retry-After a AuthApiError', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        problemResponse(429, { code: 'RateLimitExceeded' }, { 'Retry-After': '60' }),
      ),
    );

    const error: unknown = await api
      .changeOwnPassword('Temporal9$', 'NuevaClave!2')
      .catch((cause: unknown) => cause);

    expect(error).toMatchObject({
      code: 'RateLimitExceeded',
      status: 429,
      retryAfterSeconds: 60,
    });
  });

  it('changeOwnPassword un 401 InvalidCredentials se normaliza (contraseña actual errónea)', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(401, { code: 'InvalidCredentials' })),
    );

    const error: unknown = await api
      .changeOwnPassword('mala', 'NuevaClave!2')
      .catch((cause: unknown) => cause);

    expect(error).toMatchObject({ code: 'InvalidCredentials', status: 401 });
  });
});
