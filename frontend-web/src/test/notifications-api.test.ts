import { describe, expect, it, vi } from 'vitest';
import { createApiClient, type ApiFetch } from '../api-client';
import { AuthApiError } from '../features/auth/api/auth-errors';
import {
  createNotificationsApi,
  NOTIFICATIONS_FEED_PAGE_SIZE,
  type NotificationItem,
} from '../features/notifications/api/notifications-api';

/**
 * Capa API del feed de notificaciones (spec 009 T4): wrappers tipados sobre
 * openapi-fetch contra fetch inyectado (sin red). Se verifica el cable
 * kebab-case del contrato de T3 (`read-at`, `occurred-at`, `page-size`), los
 * query params `page`/`pageSize`/`unread` (camel, tri-estado: ausente = feed
 * completo), la cabecera `X-Total-Count` (con fallback al nº de ítems), el 204
 * del marcado (éxito sin cuerpo) y la normalización ProblemDetails →
 * AuthApiError con los códigos de `TenancyProblemWriter` (404 uniforme
 * `NotificationNotFound`, 409 `NotificationInvalidTransition`).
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
  return { api: createNotificationsApi(client), fetchMock };
}

const UNREAD_ID = 'aaaaaaaa-0000-0000-0000-000000000001';

const UNREAD_ITEM: NotificationItem = {
  id: UNREAD_ID,
  type: 'incident-assigned',
  channel: 'in-app',
  status: 'sent',
  'occurred-at': '2026-12-23T09:30:00Z',
};

const READ_CREATED_ITEM: NotificationItem = {
  id: 'aaaaaaaa-0000-0000-0000-000000000002',
  type: 'incident-created',
  channel: 'in-app',
  status: 'sent',
  'incident-id': 'bbbbbbbb-0000-0000-0000-0000000000b1',
  reference: 'INC-000042',
  'read-at': '2026-12-23T10:00:00Z',
  'occurred-at': '2026-12-23T09:00:00Z',
};

describe('notifications-api — feed (GET /notifications)', () => {
  it('envía page/pageSize/unread en query, lee el cuerpo kebab y el total de X-Total-Count', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(
        jsonResponse(
          200,
          { items: [UNREAD_ITEM, READ_CREATED_ITEM], page: 2, 'page-size': NOTIFICATIONS_FEED_PAGE_SIZE },
          { 'X-Total-Count': '37' },
        ),
      ),
    );

    const result = await api.listNotifications({
      page: 2,
      pageSize: NOTIFICATIONS_FEED_PAGE_SIZE,
      unread: true,
    });

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('GET');
    expect(request?.url).toBe(
      `http://api.test/api/v1/notifications?page=2&pageSize=${String(NOTIFICATIONS_FEED_PAGE_SIZE)}&unread=true`,
    );
    expect(request?.credentials).toBe('include');
    expect(result.totalCount).toBe(37);
    expect(result.page).toBe(2);
    expect(result.items[0]?.type).toBe('incident-assigned');
    // `read-at` null/ausente = no leída; la referencia SOLO la trae incident-created.
    expect(result.items[0]?.['read-at']).toBeUndefined();
    expect(result.items[1]?.reference).toBe('INC-000042');
  });

  it('omite unread cuando no se fija (tri-estado: feed completo) y cae al nº de ítems sin cabecera', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { items: [UNREAD_ITEM], page: 1, 'page-size': 10 })),
    );

    const result = await api.listNotifications({ page: 1, pageSize: 10 });

    expect(fetchMock.mock.calls[0]?.[0]?.url).toBe(
      'http://api.test/api/v1/notifications?page=1&pageSize=10',
    );
    expect(result.totalCount).toBe(1);
    expect(result.pageSize).toBe(10);
  });

  it('X-Total-Count basura cae al nº de ítems de la página (patrón incidents/users)', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { items: [UNREAD_ITEM] }, { 'X-Total-Count': 'nope' })),
    );
    await expect(api.listNotifications({ page: 1, pageSize: 10 })).resolves.toMatchObject({
      totalCount: 1,
    });
  });

  it('el 403 del feed conserva código y status para el mapeo de la UI', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(403, { code: 'Forbidden' })),
    );
    const error: unknown = await api
      .listNotifications({ page: 1, pageSize: 10 })
      .catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect((error as AuthApiError).code).toBe('Forbidden');
    expect((error as AuthApiError).status).toBe(403);
  });
});

describe('notifications-api — unread-count (GET)', () => {
  it('lee GET /api/v1/notifications/unread-count y devuelve count', async () => {
    const { api, fetchMock } = createApiWith(() => Promise.resolve(jsonResponse(200, { count: 4 })));

    await expect(api.getUnreadCount()).resolves.toBe(4);
    expect(fetchMock.mock.calls[0]?.[0]?.url).toBe(
      'http://api.test/api/v1/notifications/unread-count',
    );
  });

  it('count ausente o no numérico cae a 0 (badge sin inventar datos)', async () => {
    const missing = createApiWith(() => Promise.resolve(jsonResponse(200, {})));
    await expect(missing.api.getUnreadCount()).resolves.toBe(0);

    const garbage = createApiWith(() =>
      Promise.resolve(jsonResponse(200, { count: 'muchas' })),
    );
    await expect(garbage.api.getUnreadCount()).resolves.toBe(0);
  });
});

describe('notifications-api — marcar leída (POST /{id}/read)', () => {
  it('POST a la ruta del id y el 204 es éxito sin cuerpo', async () => {
    const { api, fetchMock } = createApiWith(() =>
      Promise.resolve(new Response(null, { status: 204 })),
    );

    await expect(api.markAsRead(UNREAD_ID)).resolves.toBeUndefined();
    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.method).toBe('POST');
    expect(request?.url).toBe(
      `http://api.test/api/v1/notifications/${UNREAD_ID}/read`,
    );
  });

  it('el 404 uniforme NotificationNotFound se normaliza con código y status (la UI lo tolera)', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(404, { code: 'NotificationNotFound' })),
    );
    const error: unknown = await api.markAsRead('n-que-ya-no-esta').catch((cause: unknown) => cause);
    expect(error).toBeInstanceOf(AuthApiError);
    expect((error as AuthApiError).code).toBe('NotificationNotFound');
    expect((error as AuthApiError).status).toBe(404);
  });

  it('el 409 NotificationInvalidTransition conserva su código defensivo', async () => {
    const { api } = createApiWith(() =>
      Promise.resolve(problemResponse(409, { code: 'NotificationInvalidTransition' })),
    );
    const error: unknown = await api.markAsRead('n-email').catch((cause: unknown) => cause);
    expect((error as AuthApiError).code).toBe('NotificationInvalidTransition');
  });

  it('un fallo de red se normaliza a NetworkError sin filtrar detalles', async () => {
    const { api } = createApiWith(() => Promise.reject(new TypeError('boom')));
    const error: unknown = await api.markAsRead('n-1').catch((cause: unknown) => cause);
    expect((error as AuthApiError).code).toBe('NetworkError');
    expect((error as AuthApiError).status).toBe(0);
  });
});
