import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { createUsersApi, type UsersListFilters } from '../features/users/api/users-api';

/**
 * Capa API del directorio (spec 003 T7): wrappers tipados sobre openapi-fetch
 * sobre el cliente generado. Se prueba contra fetch inyectado (sin red): la
 * lectura de `X-Total-Count`, el cuerpo kebab-case de invitación/cambio de rol y
 * la normalización de ProblemDetails a `AuthApiError` con su código estable.
 */
function jsonResponse(
  status: number,
  body: unknown,
  headers: Record<string, string> = {},
): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json', ...headers },
  });
}

function problemResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/problem+json' },
  });
}

function createApiWith(fetchImpl: ApiFetch) {
  const fetchMock = vi.fn<ApiFetch>(fetchImpl);
  const client = createApiClient('http://api.test', fetchMock, { credentials: 'include' });
  return { api: createUsersApi(client), fetchMock };
}

const USER_ROW = {
  id: '11111111-1111-1111-1111-111111111111',
  email: 'ana@acme.test',
  role: 'Agent',
  status: 'invited',
  'created-at': '2026-12-01T10:00:00Z',
  'activated-at': null,
};

describe('users-api (spec 003 T7)', () => {
  it('listUsers envía filtros, pide con credenciales y devuelve items + X-Total-Count', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, [USER_ROW], { 'X-Total-Count': '42' })),
    );
    const filters: UsersListFilters = { page: 2, pageSize: 10 };

    const result = await api.listUsers(filters);

    expect(result).toEqual({ items: [USER_ROW], totalCount: 42 });
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('GET');
    expect(request?.url).toBe('http://api.test/api/v1/users?page=2&pageSize=10');
    expect(request?.credentials).toBe('include');
  });

  it('listUsers usa el tamaño de página como fallback si falta X-Total-Count', async () => {
    const { api } = createApiWith(() => Promise.resolve(jsonResponse(200, [USER_ROW])));
    const result = await api.listUsers({ page: 1, pageSize: 20 });
    expect(result.totalCount).toBe(1);
  });

  it('listUsers normaliza un 403 Forbidden a AuthApiError', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(403, { code: 'Forbidden' })),
    );
    const error: unknown = await api
      .listUsers({ page: 1, pageSize: 20 })
      .catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect(error).toMatchObject({ code: 'Forbidden', status: 403 });
  });

  it('inviteUser envía initial-password (kebab) y devuelve la fila invited', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(201, {
          id: '22222222-2222-2222-2222-222222222222',
          email: 'leo@acme.test',
          role: 'Agent',
          status: 'invited',
          'password-change-required': true,
        }),
      ),
    );

    const created = await api.inviteUser({
      email: 'leo@acme.test',
      role: 'Agent',
      initialPassword: 'Temporal9$',
    });

    expect(created['password-change-required']).toBe(true);
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe('http://api.test/api/v1/users');
    expect(request?.method).toBe('POST');
    await expect(request?.clone().json()).resolves.toEqual({
      email: 'leo@acme.test',
      role: 'Agent',
      'initial-password': 'Temporal9$',
    });
  });

  it('inviteUser mapea el 409 EmailNotAvailable genérico (F-01)', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'EmailNotAvailable' })),
    );
    const error: unknown = await api
      .inviteUser({ email: 'x@acme.test', role: 'Agent', initialPassword: 'Temporal9$' })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'EmailNotAvailable', status: 409 });
  });

  it('manageUser hace PATCH al id y manda solo los campos del parche', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(200, {
          id: USER_ROW.id,
          role: 'Agent',
          status: 'active',
          'password-change-required': false,
        }),
      ),
    );

    const updated = await api.manageUser(USER_ROW.id, { status: 'active' });

    expect(updated.status).toBe('active');
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('PATCH');
    expect(request?.url).toBe(`http://api.test/api/v1/users/${USER_ROW.id}`);
    await expect(request?.clone().json()).resolves.toEqual({ status: 'active' });
  });

  it('manageUser preserva el código del 422 LastActiveAdmin', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(422, { code: 'LastActiveAdmin' })),
    );
    const error: unknown = await api
      .manageUser(USER_ROW.id, { role: 'Reporter' })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'LastActiveAdmin', status: 422 });
  });

  it('un fallo de red en listUsers se normaliza a NetworkError', async () => {
    const { api } = createApiWith((): Promise<Response> => {
      throw new TypeError('fetch failed');
    });
    const error: unknown = await api
      .listUsers({ page: 1, pageSize: 20 })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'NetworkError', status: 0 });
  });
});
