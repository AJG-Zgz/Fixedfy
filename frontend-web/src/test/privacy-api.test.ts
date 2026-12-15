import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import {
  createPrivacyApi,
  type PrivacyApi,
} from '../features/privacy/api/privacy-api';

/**
 * Capa API de privacidad RGPD (spec 004 US-7, WEB-02/T8): `GET me/export` como
 * blob tipado (`parseAs: 'blob'`, sin interpretar la PII exportada) con nombre
 * desde `Content-Disposition` y fallback documentado, y `DELETE /me` con cuerpo
 * `TwoFactorDisableRequest`. Los ProblemDetails se normalizan a `AuthApiError`
 * (código estable + `Retry-After`) sobre el cliente generado (sin `fetch`
 * suelto, AGENTS §5).
 */
function blobResponse(body: string, headers: Record<string, string> = {}): Response {
  return new Response(body, {
    status: 200,
    headers: { 'content-type': 'application/json', ...headers },
  });
}

function problemResponse(
  status: number,
  body: unknown,
  headers: Record<string, string> = {},
): Response {
  return new Response(typeof body === 'string' ? body : JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/problem+json', ...headers },
  });
}

function createApiWith(fetchImpl: ApiFetch): {
  api: PrivacyApi;
  fetchMock: ReturnType<typeof vi.fn<ApiFetch>>;
} {
  const fetchMock = vi.fn<ApiFetch>(fetchImpl);
  const client = createApiClient('http://api.test', fetchMock, { credentials: 'include' });
  return { api: createPrivacyApi(client), fetchMock };
}

describe('privacy-api export (WEB-02, GET me/export)', () => {
  it('descarga el blob y toma el nombre de Content-Disposition', async () => {
    const payload = JSON.stringify({ profile: { email: 'a@b.test' } });
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        blobResponse(payload, {
          'content-disposition': 'attachment; filename=fixedfy-data-20261215.json',
        }),
      ),
    );

    const result = await api.exportData();

    expect(result.filename).toBe('fixedfy-data-20261215.json');
    await expect(result.blob.text()).resolves.toBe(payload);
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/me/export');
    expect(request?.method).toBe('GET');
    expect(request?.credentials).toBe('include');
  });

  it('sin Content-Disposition usa el fallback fixedfy-data.json', async () => {
    const { api } = createApiWith(() => Promise.resolve(blobResponse('{}')));
    const result = await api.exportData();
    expect(result.filename).toBe('fixedfy-data.json');
  });

  it('un filename malicioso de la cabecera se sanea al basename (sin rutas)', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        blobResponse('{}', { 'content-disposition': 'attachment; filename="../../pwn/evil.json"' }),
      ),
    );
    const result = await api.exportData();
    expect(result.filename).toBe('evil.json');
  });

  it('mapea 429 con Retry-After a RateLimitExceeded + retryAfterSeconds', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        problemResponse(429, { code: 'RateLimitExceeded' }, { 'Retry-After': '90' }),
      ),
    );
    const error: unknown = await api.exportData().catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect(error).toMatchObject({
      code: 'RateLimitExceeded',
      status: 429,
      retryAfterSeconds: 90,
    });
  });

  it('mapea 401 a InvalidCredentials (incluso con cuerpo no JSON de un proxy)', async () => {
    const json = createApiWith(() =>
      Promise.resolve(problemResponse(401, { code: 'InvalidCredentials' })),
    );
    await expect(json.api.exportData()).rejects.toMatchObject({
      code: 'InvalidCredentials',
      status: 401,
    });

    const html = createApiWith(() =>
      Promise.resolve(
        new Response('<html>gate WAF</html>', { status: 401, headers: { 'content-type': 'text/html' } }),
      ),
    );
    await expect(html.api.exportData()).rejects.toMatchObject({
      code: 'InvalidCredentials',
      status: 401,
    });
  });

  it('un fallo de red se normaliza a NetworkError sin filtrar detalles', async () => {
    const { api } = createApiWith((): Promise<Response> => {
      throw new TypeError('fetch failed: bearer-secreto');
    });
    const error: unknown = await api.exportData().catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'NetworkError', status: 0 });
    if (error instanceof Error) {
      expect(error.message).not.toContain('bearer-secreto');
    }
  });
});

describe('privacy-api delete (WEB-02, DELETE /me)', () => {
  it('envía password+code y acepta 204', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    );

    await expect(api.deleteAccount('Admin123!', '123456')).resolves.toBeUndefined();

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/me');
    expect(request?.method).toBe('DELETE');
    expect(request?.credentials).toBe('include');
    await expect(request?.clone().json()).resolves.toEqual({ password: 'Admin123!', code: '123456' });
  });

  it('sin 2FA (code null) el cuerpo omite el campo code', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    );

    await api.deleteAccount('Admin123!', null);

    const request = fetchMock.mock.calls[0]?.[0];
    await expect(request?.clone().json()).resolves.toEqual({ password: 'Admin123!' });
  });

  it('mapea 401 InvalidCredentials, 400 TwoFactorCodeInvalid y 422 LastActiveAdmin', async () => {
    const unauthorized = createApiWith(() =>
      Promise.resolve(problemResponse(401, { code: 'InvalidCredentials' })),
    );
    await expect(unauthorized.api.deleteAccount('mala', '123456')).rejects.toMatchObject({
      code: 'InvalidCredentials',
      status: 401,
    });

    const badCode = createApiWith(() =>
      Promise.resolve(problemResponse(400, { code: 'TwoFactorCodeInvalid' })),
    );
    await expect(badCode.api.deleteAccount('Admin123!', '000000')).rejects.toMatchObject({
      code: 'TwoFactorCodeInvalid',
      status: 400,
    });

    const lastAdmin = createApiWith(() =>
      Promise.resolve(problemResponse(422, { code: 'LastActiveAdmin' })),
    );
    await expect(lastAdmin.api.deleteAccount('Admin123!', null)).rejects.toMatchObject({
      code: 'LastActiveAdmin',
      status: 422,
    });
  });

  it('mapea 429 con Retry-After (3/h del contrato)', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        problemResponse(429, { code: 'RateLimitExceeded' }, { 'Retry-After': '3600' }),
      ),
    );
    await expect(api.deleteAccount('Admin123!', '123456')).rejects.toMatchObject({
      code: 'RateLimitExceeded',
      retryAfterSeconds: 3600,
    });
  });
});
