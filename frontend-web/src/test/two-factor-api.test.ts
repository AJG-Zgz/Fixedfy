import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import {
  createTwoFactorApi,
  type TwoFactorApi,
} from '../features/auth/two-factor/api/two-factor-api';

/**
 * Capa API `me/2fa/*` (spec 004 WEB-01): rutas y cuerpos kebab-case tipados sobre
 * el schema generado (sin `fetch` suelto), traducción del ProblemDetails a
 * `AuthApiError` (código + Retry-After) y parseo defensivo de los bloques de
 * códigos de recuperación (una sola vista, H-14).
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

function createApiWith(fetchImpl: ApiFetch): { api: TwoFactorApi; fetchMock: ReturnType<typeof vi.fn<ApiFetch>> } {
  const fetchMock = vi.fn<ApiFetch>(fetchImpl);
  const client = createApiClient('http://api.test', fetchMock, { credentials: 'include' });
  return { api: createTwoFactorApi(client), fetchMock };
}

const RECOVERY_BLOCK = Array.from({ length: 10 }, (_v, i) => `ABCDE-${String(i + 1).padStart(5, '0')}`);

describe('two-factor-api (WEB-01, me/2fa/*)', () => {
  it('setup llama a la ruta correcta y traduce otpauth-uri a camelCase', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(200, {
          secret: 'JBSWY3DPEHPK3PXP',
          'otpauth-uri': 'otpauth://totp/Fixedfy:a@b.test?secret=JBSWY3DPEHPK3PXP',
        }),
      ),
    );

    const result = await api.setup();

    expect(result).toEqual({
      secret: 'JBSWY3DPEHPK3PXP',
      otpauthUri: 'otpauth://totp/Fixedfy:a@b.test?secret=JBSWY3DPEHPK3PXP',
    });
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/me/2fa/setup');
    expect(request?.method).toBe('POST');
    expect(request?.credentials).toBe('include');
  });

  it('setup mapea 409 TwoFactorAlreadyEnabled a AuthApiError con código estable', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'TwoFactorAlreadyEnabled' })),
    );

    const error: unknown = await api.setup().catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect(error).toMatchObject({ code: 'TwoFactorAlreadyEnabled', status: 409 });
  });

  it('activate envía {code} kebab-safe y parsea los 10 recovery-codes', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { 'recovery-codes': RECOVERY_BLOCK })),
    );

    const result = await api.activate('123456');

    expect(result.recoveryCodes).toHaveLength(10);
    expect(result.recoveryCodes[0]).toBe('ABCDE-00001');
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/me/2fa/activate');
    await expect(request?.clone().json()).resolves.toEqual({ code: '123456' });
  });

  it('activate propaga 400 TwoFactorCodeInvalid y 409 TwoFactorNotPending', async () => {
    const invalid = createApiWith(() =>
      Promise.resolve(problemResponse(400, { code: 'TwoFactorCodeInvalid' })),
    );
    await expect(invalid.api.activate('000000')).rejects.toMatchObject({
      code: 'TwoFactorCodeInvalid',
      status: 400,
    });

    const notPending = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'TwoFactorNotPending' })),
    );
    await expect(notPending.api.activate('123456')).rejects.toMatchObject({
      code: 'TwoFactorNotPending',
    });
  });

  it('un 200 de activate sin recovery-codes bien formados es Unknown, nunca códigos fantasma', async () => {
    const { api } = createApiWith(() => Promise.resolve(jsonResponse(200, {})));
    await expect(api.activate('123456')).rejects.toMatchObject({ code: 'Unknown', status: 200 });
  });

  it('regenerate llama a la ruta larga del contrato con el code', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { 'recovery-codes': RECOVERY_BLOCK })),
    );

    await api.regenerateRecoveryCodes('ABCDEF-12345');

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/me/2fa/recovery-codes/regenerate');
    await expect(request?.clone().json()).resolves.toEqual({ code: 'ABCDEF-12345' });
  });

  it('regenerate mapea 409 TwoFactorNotEnabled', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'TwoFactorNotEnabled' })),
    );
    await expect(api.regenerateRecoveryCodes('123456')).rejects.toMatchObject({
      code: 'TwoFactorNotEnabled',
    });
  });

  it('disable envía password+code y acepta 204', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    );

    await expect(api.disable('Admin123!', '123456')).resolves.toBeUndefined();

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/me/2fa/disable');
    await expect(request?.clone().json()).resolves.toEqual({ password: 'Admin123!', code: '123456' });
  });

  it('disable propaga 409 TwoFactorMandatory (admin) y 429 con Retry-After', async () => {
    const mandatory = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'TwoFactorMandatory' })),
    );
    await expect(mandatory.api.disable('Admin123!', '123456')).rejects.toMatchObject({
      code: 'TwoFactorMandatory',
      status: 409,
    });

    const limited = createApiWith(() =>
      Promise.resolve(problemResponse(429, { code: 'RateLimitExceeded' }, { 'Retry-After': '3600' })),
    );
    await expect(limited.api.disable('Admin123!', '123456')).rejects.toMatchObject({
      code: 'RateLimitExceeded',
      retryAfterSeconds: 3600,
    });
  });

  it('un fallo de red se normaliza a NetworkError sin filtrar detalles', async () => {
    const { api } = createApiWith((): Promise<Response> => {
      throw new TypeError('fetch failed: secret-en-url');
    });
    const error: unknown = await api.setup().catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'NetworkError', status: 0 });
    if (error instanceof Error) {
      expect(error.message).not.toContain('secret-en-url');
    }
  });
});
