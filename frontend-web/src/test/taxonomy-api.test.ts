import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import {
  createTaxonomyApi,
  type CategoryEntry,
  type PriorityEntry,
} from '../features/taxonomy/api/taxonomy-api';

/**
 * Capa API de la taxonomía (spec 005 T5): wrappers tipados sobre openapi-fetch
 * contra fetch inyectado (sin red). Se verifica el CUERPO kebab-case del
 * contrato de T4 (`is-active`, `sort-order`, `created-at`), la semántica parcial
 * del PATCH (ausente no viaja; `description: ""` SÍ viaja para limpiar; null
 * NUNCA), y la normalización ProblemDetails → AuthApiError con el código
 * estable (409/422/404 de spec §5).
 */
function jsonResponse(status: number, body: unknown, headers: Record<string, string> = {}): Response {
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
  return { api: createTaxonomyApi(client), fetchMock };
}

const CATEGORY_ROW: CategoryEntry = {
  id: 'aaaaaaaa-0000-0000-0000-0000000000c1',
  name: 'Hardware',
  description: null,
  'is-active': true,
  'created-at': '2026-12-16T10:00:00Z',
};

const PRIORITY_ROW: PriorityEntry = {
  id: 'bbbbbbbb-0000-0000-0000-0000000000p1',
  name: 'Crítica',
  'sort-order': 4,
  'is-active': false,
  'created-at': '2026-12-16T10:00:00Z',
};

async function bodyOf(call: Parameters<ApiFetch> | undefined): Promise<Record<string, unknown>> {
  const request = call?.[0];
  expect(request).toBeInstanceOf(Request);
  return (await request?.clone().json()) as Record<string, unknown>;
}

describe('taxonomy-api — lectura (US-1/US-2)', () => {
  it('listCategories hace GET con credenciales y devuelve las filas kebab-case tal cual', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, [CATEGORY_ROW])),
    );
    const rows = await api.listCategories();

    expect(rows).toEqual([CATEGORY_ROW]);
    expect(rows[0]?.['is-active']).toBe(true);
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('GET');
    expect(request?.url).toBe('http://api.test/api/v1/categories');
    expect(request?.credentials).toBe('include');
  });

  it('listPriorities devuelve el orden del backend sin reordenar en cliente', async () => {
    const second: PriorityEntry = { ...PRIORITY_ROW, id: 'bbbbbbbb-0000-0000-0000-0000000000p2', name: 'Baja', 'sort-order': 1 };
    const { api } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, [PRIORITY_ROW, second])),
    );
    const rows = await api.listPriorities();

    // Entrega: Crítica(4) antes que Baja(1) — la capa API NO ordena (spec §6).
    expect(rows.map((row) => row['sort-order'])).toEqual([4, 1]);
    expect(rows[0]?.name).toBe('Crítica');
  });

  it('un 401 de sesión se normaliza a AuthApiError con su status', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(401, { code: 'InvalidCredentials' })),
    );
    const error: unknown = await api.listCategories().catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect(error).toMatchObject({ code: 'InvalidCredentials', status: 401 });
  });
});

describe('taxonomy-api — crear (US-3)', () => {
  it('createCategory envía name/description kebab y devuelve la fila del 201', async () => {
    const created = { ...CATEGORY_ROW, name: 'Impresoras', description: 'AFMs y tóner' };
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(201, created, { Location: '/api/v1/categories/x' })),
    );

    const result = await api.createCategory({ name: 'Impresoras', description: 'AFMs y tóner' });

    expect(result.name).toBe('Impresoras');
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('POST');
    expect(request?.url).toBe('http://api.test/api/v1/categories');
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({
      name: 'Impresoras',
      description: 'AFMs y tóner',
    });
  });

  it('createPriority envía sort-order (kebab) y el 409 PriorityDuplicateName se traduce a código estable', async () => {
    const ok = createApiWith(() => Promise.resolve(jsonResponse(201, PRIORITY_ROW)));
    await ok.api.createPriority({ name: 'Crítica', sortOrder: 4 });
    await expect(bodyOf(ok.fetchMock.mock.calls[0])).resolves.toEqual({
      name: 'Crítica',
      'sort-order': 4,
    });

    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'PriorityDuplicateName' })),
    );
    const error: unknown = await api
      .createPriority({ name: 'critica', sortOrder: 5 })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'PriorityDuplicateName', status: 409 });
  });

  it('el 422 TaxonomyLimitExceeded conserva código y status para el mapeo t()', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(422, { code: 'TaxonomyLimitExceeded' })),
    );
    const error: unknown = await api
      .createCategory({ name: 'Extra', description: null })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'TaxonomyLimitExceeded', status: 422 });
  });
});

describe('taxonomy-api — editar/desactivar (US-4)', () => {
  it('updateCategory envía SOLO los campos del parche (PATCH parcial, null = ausente)', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { ...CATEGORY_ROW, 'is-active': false })),
    );

    await api.updateCategory(CATEGORY_ROW.id, { isActive: false });

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('PATCH');
    expect(request?.url).toBe(`http://api.test/api/v1/categories/${CATEGORY_ROW.id}`);
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({
      'is-active': false,
    });
  });

  it('description "" viaja para limpiar la descripción; undefined se omite', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, CATEGORY_ROW)),
    );
    await api.updateCategory(CATEGORY_ROW.id, { name: 'Hardware', description: '' });
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({
      name: 'Hardware',
      description: '',
    });
  });

  it('updatePriority cambia sort-order con clave kebab y mapea el 404 uniforme', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { ...PRIORITY_ROW, 'sort-order': 2 })),
    );
    await api.updatePriority(PRIORITY_ROW.id, { sortOrder: 2 });
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({
      'sort-order': 2,
    });

    const notFound = createApiWith(() =>
      Promise.resolve(problemResponse(404, { code: 'PriorityNotFound' })),
    );
    const error: unknown = await notFound.api
      .updatePriority('otro-tenant', { isActive: false })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'PriorityNotFound', status: 404 });
  });

  it('un fallo de red se normaliza a NetworkError sin filtrar detalles', async () => {
    const { api } = createApiWith(() => Promise.reject(new TypeError('fetch failed')));
    const error: unknown = await api.listCategories().catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'NetworkError', status: 0 });
  });
});
