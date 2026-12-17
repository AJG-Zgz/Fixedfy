/**
 * Spec 006 T6 — capa API del feature sobre el cliente generado (contrato canónico
 * T8, fetch inyectado sin red; patrón de `two-factor-flow.test.tsx` de 004):
 * envelope `{items, page, page-size}` + cabecera `X-Total-Count` (degradación a
 * `null` si falta — heurística en `pagination.ts`), clamp 1/20/100 ANTES de
 * enviar, payload kebab del POST, id desde `Location` si el cuerpo no lo trae,
 * y errores ProblemDetails → `TicketingApiError` con código estable.
 */
import { createApiClient } from '@/api-client';
import { createTicketingApi, type TicketingApi } from '@/features/ticketing/ticketing-api';

interface Stub {
  status: number;
  body: unknown;
  headers?: Record<string, string>;
}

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

/** `?page=..&pageSize=..` parseado a mano (sin `URLSearchParams`: entorno RN). */
function queryOf(url: string): Record<string, string> {
  const index = url.indexOf('?');
  const search = index >= 0 ? url.slice(index + 1) : '';
  const out: Record<string, string> = {};
  for (const pair of search.split('&')) {
    const [rawKey, rawValue] = pair.split('=');
    if (typeof rawKey === 'string' && rawKey !== '') {
      out[decodeURIComponent(rawKey)] = decodeURIComponent(rawValue ?? '');
    }
  }
  return out;
}

interface StubbedApi {
  readonly api: TicketingApi;
  readonly calls: { url: string; method: string; body?: unknown }[];
}

function stubbedApi(routes: Record<string, Stub>): StubbedApi {
  const calls: StubbedApi['calls'] = [];
  const client = createApiClient({
    baseUrl: 'https://api.test',
    // Sin sesión registrada: los 401 de prueba no entran en el ciclo refresh.
    getSession: () => null,
    fetch: async (request: Request) => {
      const withoutOrigin = request.url.replace(/^[a-z][a-z0-9+.-]*:\/\/[^/]+/iu, '');
      const path = withoutOrigin.split('?')[0] ?? '';
      let body: unknown;
      try {
        body = JSON.parse((await request.text()) || 'null');
      } catch {
        body = undefined;
      }
      calls.push({ url: request.url, method: request.method, body });
      const route = routes[path];
      if (route === undefined) {
        throw new Error(`ruta no stubbeada: ${path}`);
      }
      return jsonStub(route);
    },
  });
  return { api: createTicketingApi(client), calls };
}

const ITEM = {
  id: 'inc-uuid-1',
  reference: 'INC-000001',
  title: 'Impresora atascada',
  status: 'Open',
  'category-id': 'cat-1',
  'category-name': 'Hardware',
  'priority-id': 'pri-1',
  'priority-name': 'Media',
  'created-by': 'user-1',
  'created-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:00:00Z',
};

describe('ticketing-api: GET /api/v1/incidents (US-2)', () => {
  it('EnviaQuery_page/pageSize y normaliza envelope + X-Total-Count', async () => {
    const { api, calls } = stubbedApi({
      '/api/v1/incidents': {
        status: 200,
        body: { items: [ITEM], page: 2, 'page-size': 50 },
        headers: { 'X-Total-Count': '41' },
      },
    });

    const page = await api.listIncidents({ page: 2, pageSize: 50 });
    expect(queryOf(calls[0]?.url ?? '')).toEqual({ page: '2', pageSize: '50' });
    expect(page).toEqual({ items: [ITEM], page: 2, pageSize: 50, totalCount: 41 });
  });

  it('SinCabeceraTotalCount_oBasura → null (degrada a heurística, nunca inventa)', async () => {
    const sinCabecera = stubbedApi({
      '/api/v1/incidents': { status: 200, body: { items: [ITEM], page: 1, 'page-size': 20 } },
    });
    expect((await sinCabecera.api.listIncidents({ page: 1, pageSize: 20 })).totalCount).toBeNull();

    const basura = stubbedApi({
      '/api/v1/incidents': {
        status: 200,
        body: { items: [] },
        headers: { 'X-Total-Count': 'no-es-numero' },
      },
    });
    expect((await basura.api.listIncidents({ page: 1, pageSize: 20 })).totalCount).toBeNull();
  });

  it('CuerpoSinItems → items=[] (contrato defensivo, no lanza)', async () => {
    const { api } = stubbedApi({ '/api/v1/incidents': { status: 200, body: {} } });
    const page = await api.listIncidents({ page: 1, pageSize: 20 });
    expect(page.items).toEqual([]);
    expect(page.page).toBe(1);
    expect(page.pageSize).toBe(20);
  });

  it('ClampAntesDeEnviar: page=0→1 y pageSize=500→100 (jamás provoca su propio 400)', async () => {
    const { api, calls } = stubbedApi({
      '/api/v1/incidents': { status: 200, body: { items: [] } },
    });
    await api.listIncidents({ page: 0, pageSize: 500 });
    expect(queryOf(calls[0]?.url ?? '')).toEqual({ page: '1', pageSize: '100' });
  });

  it('403Forbidden → TicketingApiError con código y status', async () => {
    const { api } = stubbedApi({
      '/api/v1/incidents': { status: 403, body: { code: 'Forbidden', title: 'Prohibido' } },
    });
    await expect(api.listIncidents({ page: 1, pageSize: 20 })).rejects.toMatchObject({
      code: 'Forbidden',
      status: 403,
    });
  });
});

describe('ticketing-api: POST /api/v1/incidents (US-1)', () => {
  it('PayloadKebab_exacto (category-id/priority-id en el cable)', async () => {
    const { api, calls } = stubbedApi({
      '/api/v1/incidents': {
        status: 201,
        body: { ...ITEM, description: 'El equipo no imprime' },
        headers: { Location: '/api/v1/incidents/inc-uuid-1' },
      },
    });

    const result = await api.createIncident({
      title: 'Impresora atascada',
      description: 'El equipo no imprime',
      categoryId: 'cat-1',
      priorityId: 'pri-1',
    });

    expect(calls[0]?.method).toBe('POST');
    expect(calls[0]?.body).toEqual({
      title: 'Impresora atascada',
      description: 'El equipo no imprime',
      'category-id': 'cat-1',
      'priority-id': 'pri-1',
    });
    expect(result.incidentId).toBe('inc-uuid-1');
  });

  it('CuerpoSinId → id extraído de Location (fallback del contrato)', async () => {
    const { api } = stubbedApi({
      '/api/v1/incidents': {
        status: 201,
        body: { reference: 'INC-000002' },
        headers: { Location: 'https://api.test/api/v1/incidents/abc-123' },
      },
    });
    const result = await api.createIncident({
      title: 't',
      description: 'd',
      categoryId: 'c',
      priorityId: 'p',
    });
    expect(result.incidentId).toBe('abc-123');
  });

  it('422InvalidCategory se propaga uniforme (D6, sin oráculo)', async () => {
    const { api } = stubbedApi({
      '/api/v1/incidents': { status: 422, body: { code: 'InvalidCategory' } },
    });
    await expect(
      api.createIncident({ title: 't', description: 'd', categoryId: 'c-inactiva', priorityId: 'p' }),
    ).rejects.toMatchObject({ code: 'InvalidCategory', status: 422 });
  });

  it('400conFieldErrors viajan como claves (nunca valores: PII)', async () => {
    const { api } = stubbedApi({
      '/api/v1/incidents': {
        status: 400,
        body: { code: 'ValidationFailed', errors: { Title: ['obligatorio'] } },
      },
    });
    const error = await api
      .createIncident({ title: '', description: 'd', categoryId: 'c', priorityId: 'p' })
      .catch((cause: unknown) => cause);
    if (!(error instanceof Error)) {
      throw new Error('se esperaba TicketingApiError');
    }
    const ticketingError = error as { fieldErrors?: Record<string, readonly string[]> };
    expect(ticketingError.fieldErrors?.Title).toEqual(['obligatorio']);
  });
});

describe('ticketing-api: GET /api/v1/incidents/{id} (US-3) y taxonomía (005)', () => {
  it('Detalle200 devuelve cuerpo completo con description', async () => {
    const { api } = stubbedApi({
      '/api/v1/incidents/inc-uuid-1': {
        status: 200,
        body: { ...ITEM, description: 'Markdown **crudo**' },
      },
    });
    const detail = await api.getIncident('inc-uuid-1');
    expect(detail.description).toBe('Markdown **crudo**');
  });

  it('404IncidentNotFound uniforme (inexistente o de otro tenant)', async () => {
    const { api } = stubbedApi({
      '/api/v1/incidents/no-existe': { status: 404, body: { code: 'IncidentNotFound' } },
    });
    await expect(api.getIncident('no-existe')).rejects.toMatchObject({
      code: 'IncidentNotFound',
      status: 404,
    });
  });

  it('Categories/Priorities: arrays y defensa anti-cuerpo-loco', async () => {
    const { api } = stubbedApi({
      '/api/v1/categories': {
        status: 200,
        body: [{ id: 'c1', name: 'Hardware', 'is-active': true, 'created-at': 'x' }],
      },
      '/api/v1/priorities': { status: 200, body: { sorpresa: 'no es array' } },
    });
    expect(await api.listCategories()).toHaveLength(1);
    expect(await api.listPriorities()).toEqual([]);
  });

  it('Fallo de red (fetch lanza) → NetworkError sin filtrar el mensaje original', async () => {
    const client = createApiClient({
      baseUrl: 'https://api.test',
      getSession: () => null,
      fetch: async () => {
        throw new TypeError('net::ERR https://api.test/...');
      },
    });
    const api = createTicketingApi(client);
    const error = await api.getIncident('x').catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(Error);
    expect((error as { code?: string }).code).toBe('NetworkError');
    expect((error as Error).message).not.toContain('api.test');
  });
});
