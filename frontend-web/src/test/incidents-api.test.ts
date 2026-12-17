import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import {
  createIncidentsApi,
  type IncidentListItem,
} from '../features/incidents/api/incidents-api';

/**
 * Capa API de incidencias (spec 006 US-1…US-3, tarea T5 web): wrappers tipados
 * sobre openapi-fetch contra fetch inyectado (sin red). Se verifica el CUERPO
 * kebab-case del contrato canónico de T8 (`category-id`, `priority-id`,
 * `page-size`, `created-at`), la cabecera `X-Total-Count` (con fallback al
 * tamaño de página cuando falta o es basura), la resolución del id del 201
 * (cuerpo o `Location`), y la normalización ProblemDetails → AuthApiError con
 * los códigos estables de §5 (422 `InvalidCategory`/`InvalidPriority`, 403
 * `QuotaExceeded`, 404 `IncidentNotFound`). Sin PII: ni título ni descripción
 * del input viajan al error.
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
  return { api: createIncidentsApi(client), fetchMock };
}

const LIST_ITEM_ID = 'aaaaaaaa-0000-0000-0000-000000000001';

const LIST_ITEM: IncidentListItem = {
  id: LIST_ITEM_ID,
  reference: 'INC-000002',
  title: 'Impresora atascada en recepción',
  status: 'Open',
  'category-id': 'aaaaaaaa-0000-0000-0000-0000000000c1',
  'category-name': 'Hardware',
  'priority-id': 'bbbbbbbb-0000-0000-0000-0000000000p1',
  'priority-name': 'Crítica',
  'created-by': 'cccccccc-0000-0000-0000-000000000003',
  'created-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:00:00Z',
};

const FULL_INCIDENT = {
  ...LIST_ITEM,
  description: 'El equipo no imprime desde ayer.\n**Probado** con otro cable.',
  'updated-at': null,
};

async function bodyOf(call: Parameters<ApiFetch> | undefined): Promise<Record<string, unknown>> {
  const request = call?.[0];
  expect(request).toBeInstanceOf(Request);
  return (await request?.clone().json()) as Record<string, unknown>;
}

describe('incidents-api — lista (US-2)', () => {
  it('GET con page/pageSize en query, cuerpo envoltorio y total de X-Total-Count', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(
          200,
          { items: [LIST_ITEM], page: 2, 'page-size': 10 },
          { 'X-Total-Count': '42' },
        ),
      ),
    );

    const result = await api.listIncidents({ page: 2, pageSize: 10 });

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('GET');
    expect(request?.url).toBe('http://api.test/api/v1/incidents?page=2&pageSize=10');
    expect(request?.credentials).toBe('include');
    expect(result.totalCount).toBe(42);
    expect(result.page).toBe(2);
    // `page-size` viaja kebab en el cuerpo (T8).
    expect(result.pageSize).toBe(10);
    expect(result.items[0]?.reference).toBe('INC-000002');
    // El tipo de lista NO declara `description` (US-2) y la capa API no la inventa.
    expect(result.items[0]).not.toHaveProperty('description');
  });

  it('X-Total-Count ausente o no numérica cae al número de items de la página', async () => {
    const missing = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { items: [LIST_ITEM, { ...LIST_ITEM, id: 'x-2' }] })),
    );
    await expect(missing.api.listIncidents({ page: 1, pageSize: 20 })).resolves.toMatchObject({
      totalCount: 2,
      page: 1,
      pageSize: 20,
    });

    const garbage = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { items: [] }, { 'X-Total-Count': 'nope' })),
    );
    await expect(garbage.api.listIncidents({ page: 1, pageSize: 20 })).resolves.toMatchObject({
      totalCount: 0,
    });
  });

  it('el 403 Forbidden de la lista conserva código y status para el mapeo t()', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(403, { code: 'Forbidden' })),
    );
    const error: unknown = await api
      .listIncidents({ page: 1, pageSize: 20 })
      .catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect(error).toMatchObject({ code: 'Forbidden', status: 403 });
  });
});

describe('incidents-api — crear (US-1)', () => {
  it('POST envía category-id/priority-id kebab y devuelve 201 con id del cuerpo', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(201, FULL_INCIDENT, { Location: '/api/v1/incidents/inc-1' })),
    );

    const result = await api.createIncident({
      title: 'Impresora atascada en recepción',
      description: 'El equipo no imprime desde ayer.',
      categoryId: 'aaaaaaaa-0000-0000-0000-0000000000c1',
      priorityId: 'bbbbbbbb-0000-0000-0000-0000000000p1',
    });

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('POST');
    expect(request?.url).toBe('http://api.test/api/v1/incidents');
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({
      title: 'Impresora atascada en recepción',
      description: 'El equipo no imprime desde ayer.',
      'category-id': 'aaaaaaaa-0000-0000-0000-0000000000c1',
      'priority-id': 'bbbbbbbb-0000-0000-0000-0000000000p1',
    });
    expect(result.incidentId).toBe('aaaaaaaa-0000-0000-0000-000000000001');
    expect(result.incident.reference).toBe('INC-000002');
    expect(result.incident.status).toBe('Open');
  });

  it('si el 201 viniera sin id en el cuerpo, se extrae de la cabecera Location', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(201, { reference: 'INC-000007' }, { Location: '/api/v1/incidents/xyz-789' }),
      ),
    );
    const result = await api.createIncident({
      title: 'Título',
      description: 'Descripción',
      categoryId: 'cat-1',
      priorityId: 'pri-1',
    });
    expect(result.incidentId).toBe('xyz-789');
  });

  it('el 422 InvalidCategory/InvalidPriority normaliza código y status SIN PII en el error', async () => {
    const badCategory = createApiWith(() =>
      Promise.resolve(problemResponse(422, { code: 'InvalidCategory' })),
    );
    const error1: unknown = await badCategory.api
      .createIncident({
        title: 'Impresora atascada',
        description: 'contiene datos personales: DNI 12345678X',
        categoryId: 'cat-inactiva',
        priorityId: 'pri-1',
      })
      .catch((cause: unknown) => cause);
    expect(error1).toMatchObject({ code: 'InvalidCategory', status: 422 });
    const err1 = error1 as AuthApiError;
    expect(JSON.stringify({ message: err1.message, code: err1.code, fields: err1.fieldErrors })).not.toContain(
      'datos personales',
    );

    const badPriority = createApiWith(() =>
      Promise.resolve(problemResponse(422, { code: 'InvalidPriority' })),
    );
    const error2: unknown = await badPriority.api
      .createIncident({ title: 'T', description: 'D', categoryId: 'c', priorityId: 'p' })
      .catch((cause: unknown) => cause);
    expect(error2).toMatchObject({ code: 'InvalidPriority', status: 422 });
  });

  it('el 403 QuotaExceeded (cuota de 001) y el 400 ValidationFailed conservan su código', async () => {
    const quota = createApiWith(() =>
      Promise.resolve(problemResponse(403, { code: 'QuotaExceeded' })),
    );
    const error: unknown = await quota.api
      .createIncident({ title: 'T', description: 'D', categoryId: 'c', priorityId: 'p' })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'QuotaExceeded', status: 403 });

    const badRequest = createApiWith(() =>
      Promise.resolve(
        problemResponse(400, { code: 'ValidationFailed', errors: { Title: ['campo requerido'] } }),
      ),
    );
    const error2 = (await badRequest.api
      .createIncident({ title: '', description: 'D', categoryId: 'c', priorityId: 'p' })
      .catch((cause: unknown) => cause)) as AuthApiError;
    expect(error2.code).toBe('ValidationFailed');
    expect(error2.fieldErrors.Title).toEqual(['campo requerido']);
  });

  it('un 400 sin code en el cuerpo cae al fallback ValidationFailed', async () => {
    const { api } = createApiWith(() => Promise.resolve(problemResponse(400, {})));
    const error: unknown = await api
      .createIncident({ title: 'T', description: 'D', categoryId: 'c', priorityId: 'p' })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'ValidationFailed', status: 400 });
  });
});

describe('incidents-api — detalle (US-3)', () => {
  it('GET /{id} devuelve el detalle completo con description', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, FULL_INCIDENT)),
    );
    const detail = await api.getIncident(LIST_ITEM_ID);
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe(`http://api.test/api/v1/incidents/${LIST_ITEM_ID}`);
    expect(detail.description).toContain('no imprime');
    expect(detail['updated-at']).toBeNull();
  });

  it('el 404 IncidentNotFound uniforme (inexistente o cross-tenant) preserva código', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(404, { code: 'IncidentNotFound' })),
    );
    const error: unknown = await api.getIncident('otro-tenant').catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'IncidentNotFound', status: 404 });
  });

  it('un fallo de red se normaliza a NetworkError sin filtrar detalles', async () => {
    const { api } = createApiWith(() => Promise.reject(new TypeError('fetch failed')));
    const error: unknown = await api
      .listIncidents({ page: 1, pageSize: 20 })
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'NetworkError', status: 0 });
  });
});
