import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { createIncidentsApi } from '../features/incidents/api/incidents-api';

/**
 * Capa API del ciclo de vida (spec 007 US-1…US-3, tarea T5 web): cuerpos
 * kebab-case del contrato canónico de T4/T8 sobre fetch inyectado (sin red) y
 * normalización ProblemDetails → AuthApiError con los CÓDIGOS ESTABLES cortos
 * que emite `TenancyProblemWriter` (`InvalidTransition`/`AlreadyAssigned`,
 * `InvalidAssignee`/`EmptyAgentPool`, `TransitionForbidden`/`AssignForbidden`/
 * `InternalCommentForbidden`, `InvalidTargetStatus`). Se verifica además el XOR
 * estricto del body de asignación (nunca viajan `assignee-id` y `auto` a la vez:
 * eso sería un 400 propio) y que ningún input (body del comentario) se copia al
 * error (PII, AGENTS §3).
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

const ID = 'aaaaaaaa-0000-0000-0000-000000000001';

const STATE_RESPONSE = {
  id: ID,
  reference: 'INC-000001',
  title: 'Impresora atascada en recepción',
  description: 'El equipo no imprime desde ayer.',
  status: 'InProgress',
  'category-id': 'aaaaaaaa-0000-0000-0000-0000000000c1',
  'category-name': 'Hardware',
  'priority-id': 'bbbbbbbb-0000-0000-0000-0000000000p1',
  'priority-name': 'Crítica',
  'assigned-to': null,
  'assigned-at': null,
  'created-by': 'cccccccc-0000-0000-0000-000000000003',
  'created-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:00:00Z',
  'updated-at': '2026-12-16T10:05:00Z',
};

async function bodyOf(call: Parameters<ApiFetch> | undefined): Promise<Record<string, unknown>> {
  const request = call?.[0];
  expect(request).toBeInstanceOf(Request);
  return (await request?.clone().json()) as Record<string, unknown>;
}

describe('incidents-api — transition (007 US-1)', () => {
  it('POST /{id}/transition envía `to` kebab y devuelve la incidencia mutada', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, STATE_RESPONSE)),
    );

    const result = await api.transitionIncident(ID, 'in-progress');

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('POST');
    expect(request?.url).toBe(`http://api.test/api/v1/incidents/${ID}/transition`);
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({ to: 'in-progress' });
    // La respuesta viaja con el literal del VO (fixture canónico: "InProgress").
    expect(result.status).toBe('InProgress');
    expect(result['updated-at']).toBe('2026-12-16T10:05:00Z');
  });

  it('el 409 InvalidTransition (máquina/carrera/D8) y el 403 TransitionForbidden conservan código y status', async () => {
    const conflict = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'InvalidTransition' })),
    );
    const error1 = (await conflict.api
      .transitionIncident(ID, 'closed')
      .catch((cause: unknown) => cause)) as AuthApiError;
    expect(error1).toBeInstanceOf(AuthApiError);
    expect(error1).toMatchObject({ code: 'InvalidTransition', status: 409 });

    const forbidden = createApiWith(() =>
      Promise.resolve(problemResponse(403, { code: 'TransitionForbidden' })),
    );
    const error2: unknown = await forbidden.api
      .transitionIncident(ID, 'in-progress')
      .catch((cause: unknown) => cause);
    expect(error2).toMatchObject({ code: 'TransitionForbidden', status: 403 });
  });

  it('el 404 IncidentNotFound uniforme y el 400 InvalidTargetStatus llegan traducibles', async () => {
    const notFound = createApiWith(() =>
      Promise.resolve(problemResponse(404, { code: 'IncidentNotFound' })),
    );
    const error: unknown = await notFound.api
      .transitionIncident('otro-tenant', 'open')
      .catch((cause: unknown) => cause);
    expect(error).toMatchObject({ code: 'IncidentNotFound', status: 404 });

    const invalidTarget = createApiWith(() =>
      Promise.resolve(problemResponse(400, { code: 'InvalidTargetStatus' })),
    );
    const error2: unknown = await invalidTarget.api
      .transitionIncident(ID, 'wont-fix' as never)
      .catch((cause: unknown) => cause);
    expect(error2).toMatchObject({ code: 'InvalidTargetStatus', status: 400 });
  });

  it('un 200 sin cuerpo (contrato defensivo) se normaliza a error, nunca a undefined', async () => {
    const { api } = createApiWith(() => Promise.resolve(new Response(null, { status: 200 })));
    const error: unknown = await api
      .transitionIncident(ID, 'resolved')
      .catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
  });
});

describe('incidents-api — assign (007 US-2, XOR estricto)', () => {
  it('auto: viaja SOLO {auto:true} (sin assignee-id → sin 400 propio)', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { ...STATE_RESPONSE, 'assigned-to': 'agent-1' })),
    );

    await api.assignIncident(ID, { auto: true });

    expect(fetchMock.mock.calls[0]?.[0]?.url).toBe(`http://api.test/api/v1/incidents/${ID}/assign`);
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({ auto: true });
  });

  it('manual: viaja SOLO {assignee-id} kebab (sin auto)', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { ...STATE_RESPONSE, 'assigned-to': 'agent-1' })),
    );

    const result = await api.assignIncident(ID, { assigneeId: 'agent-1' });

    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({ 'assignee-id': 'agent-1' });
    expect(result['assigned-to']).toBe('agent-1');
  });

  it('manual SIN id manda assignee-id vacío (el validador del backend responde 400 — sin inventar payload)', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(problemResponse(400, { code: 'ValidationFailed' })),
    );
    const error: unknown = await api
      .assignIncident(ID, {})
      .catch((cause: unknown) => cause);
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({ 'assignee-id': '' });
    expect(error).toMatchObject({ code: 'ValidationFailed', status: 400 });
  });

  it('409 AlreadyAssigned, 422 InvalidAssignee/EmptyAgentPool y 403 AssignForbidden conservan su código', async () => {
    const cases: Array<[number, string]> = [
      [409, 'AlreadyAssigned'],
      [422, 'InvalidAssignee'],
      [422, 'EmptyAgentPool'],
      [403, 'AssignForbidden'],
    ];
    for (const [status, code] of cases) {
      const { api } = createApiWith(() => Promise.resolve(problemResponse(status, { code })));
      const error: unknown = await api
        .assignIncident(ID, { auto: true })
        .catch((cause: unknown) => cause);
      expect(error).toMatchObject({ code, status });
    }
  });
});

describe('incidents-api — comments (007 US-3, D8/D9)', () => {
  it('POST /{id}/comments envía body + is-internal kebab y 201 con el comentario', async () => {
    const comment = {
      id: 'c1',
      'incident-id': ID,
      'author-id': 'agent-1',
      body: 'Revisado el equipo.',
      'is-internal': true,
      'created-at': '2026-12-16T10:06:00Z',
    };
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(201, comment, { Location: `/api/v1/incidents/${ID}/comments/c1` })),
    );

    const result = await api.addIncidentComment(ID, { body: 'Revisado el equipo.', isInternal: true });

    expect(fetchMock.mock.calls[0]?.[0]?.url).toBe(`http://api.test/api/v1/incidents/${ID}/comments`);
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({
      body: 'Revisado el equipo.',
      'is-internal': true,
    });
    expect(result.id).toBe('c1');
    expect(result['is-internal']).toBe(true);
  });

  it('el público viaja con is-internal:false (un comentario sin marca es siempre público)', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(201, { id: 'c2', 'is-internal': false })),
    );
    await api.addIncidentComment(ID, { body: 'Público.', isInternal: false });
    await expect(bodyOf(fetchMock.mock.calls[0])).resolves.toEqual({
      body: 'Público.',
      'is-internal': false,
    });
  });

  it('409 InvalidTransition (comentar en Closed, D8), 403 InternalCommentForbidden (D9) y 400 de forma', async () => {
    const closed = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'InvalidTransition' })),
    );
    const error1: unknown = await closed.api
      .addIncidentComment(ID, { body: 'Tarde.', isInternal: false })
      .catch((cause: unknown) => cause);
    expect(error1).toMatchObject({ code: 'InvalidTransition', status: 409 });

    const internal = createApiWith(() =>
      Promise.resolve(problemResponse(403, { code: 'InternalCommentForbidden' })),
    );
    const error2: unknown = await internal.api
      .addIncidentComment(ID, { body: 'Interno.', isInternal: true })
      .catch((cause: unknown) => cause);
    expect(error2).toMatchObject({ code: 'InternalCommentForbidden', status: 403 });

    const shape = createApiWith(() => Promise.resolve(problemResponse(400, {})));
    const error3: unknown = await shape.api
      .addIncidentComment(ID, { body: '', isInternal: false })
      .catch((cause: unknown) => cause);
    expect(error3).toMatchObject({ code: 'ValidationFailed', status: 400 });
  });

  it('sin PII: el body no se copia al error normalizado', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(400, { code: 'ValidationFailed' })),
    );
    const error = (await api
      .addIncidentComment(ID, { body: 'contiene DNI 12345678X', isInternal: false })
      .catch((cause: unknown) => cause)) as AuthApiError;
    expect(JSON.stringify({ message: error.message, code: error.code })).not.toContain('DNI');
  });
});
