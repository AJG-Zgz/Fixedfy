import type { ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import { authApiErrorFromResponse, toAuthApiError } from '../../auth/api/auth-errors';
import { sessionApiClient } from '../../auth/api/session-client';

/**
 * Capa API del feed de notificaciones in-app (spec 009 US-4/US-5, tarea T4 web).
 * Tipada sobre el contrato regenerado desde el fixture canónico (endpoints de
 * T3: `listNotifications`, `getUnreadNotificationsCount`, `markNotificationRead`):
 * NUNCA `fetch` suelto ni `any` (AGENTS §5). El cuerpo viaja kebab-case
 * (`incident-id`, `read-at`, `occurred-at`, `page-size`); los QUERY params son
 * `page`/`pageSize`/`unread` (camel, como `listIncidents` — el parseo es del
 * backend). Los enums `type`/`channel`/`status` llegan como STRINGS kebab del
 * dominio (decisión T3): el union generado los tipa sin parseo extra.
 *
 * Contrato verificado en `schema.ts` (regenerado 2026-12-23, hash del fixture
 * `08461cb4…`):
 * - `GET /api/v1/notifications` → 200 `{items, page, page-size}` + `X-Total-Count`
 *   (el total SOLO en la cabecera, convención roadmap §4; `?unread` tri-estado:
 *   ausente = feed completo). Items sin PII: `title` no existe en el read model.
 * - `GET /api/v1/notifications/unread-count` → 200 `{count}` (badge de la campana).
 * - `POST /api/v1/notifications/{id}/read` → 204 idempotente; 404 UNIFORME
 *   `NotificationNotFound` (inexistente ≡ ajena ≡ cross-tenant, sin oráculo) y
 *   409 `NotificationInvalidTransition` defensivo (canal email/estado no-Sent).
 *
 * Como en 006–008, todos los campos del response son opcionales en el schema
 * (contrato defensivo): la capa NO lanza ni normaliza huecos — la UI los pinta
 * con claves i18n de fallback. Los errores ProblemDetails se normalizan a
 * `AuthApiError` (código estable + status) como en incidents/users; ningún
 * contenido del error se reenvía a la UI (AGENTS §3: sin PII en mensajes).
 */

type NotificationItemResponse = components['schemas']['NotificationItemResponse'];

/** Item del feed (leído/no leído según `read-at`; `reference` solo en `incident-created`). */
export type NotificationItem = NotificationItemResponse;

/** Tamaño de página del panel de la campana (feed ligero; techo de contrato 100). */
export const NOTIFICATIONS_FEED_PAGE_SIZE = 10;

export interface NotificationsFeedFilters {
  readonly page: number;
  readonly pageSize: number;
  /** `undefined` (ausente) = feed completo; `true` = solo no leídas. */
  readonly unread?: boolean;
}

export interface NotificationsFeedPage {
  readonly items: readonly NotificationItem[];
  readonly page: number;
  readonly pageSize: number;
  /** Valor de la cabecera `X-Total-Count` (total del MISMO filtro; fallback: items). */
  readonly totalCount: number;
}

export interface NotificationsApi {
  readonly listNotifications: (filters: NotificationsFeedFilters) => Promise<NotificationsFeedPage>;
  readonly getUnreadCount: () => Promise<number>;
  readonly markAsRead: (id: string) => Promise<void>;
}

/** Espejo de `parseTotalCount` (users-api/incidents-api): cabecera o fallback ítems. */
function parseTotalCount(response: Response, fallback: number): number {
  const raw = response.headers.get('X-Total-Count');
  if (raw === null) {
    return fallback;
  }
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) && parsed >= 0 ? parsed : fallback;
}

/** Construye la API de notificaciones sobre el cliente generado (inyectable). */
export function createNotificationsApi(client: ApiClient): NotificationsApi {
  return {
    async listNotifications(filters): Promise<NotificationsFeedPage> {
      try {
        const { data, error, response } = await client.GET('/api/v1/notifications', {
          params: {
            query: {
              page: filters.page,
              pageSize: filters.pageSize,
              ...(filters.unread === undefined ? {} : { unread: filters.unread }),
            },
          },
        });
        if (!response.ok) {
          // 400 de forma (page/pageSize/unread), 401/403 de sesión/gates.
          throw authApiErrorFromResponse(error, response);
        }
        const items = data?.items ?? [];
        return {
          items,
          page: data?.page ?? filters.page,
          pageSize: data?.['page-size'] ?? filters.pageSize,
          totalCount: parseTotalCount(response, items.length),
        };
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async getUnreadCount(): Promise<number> {
      try {
        const { data, error, response } = await client.GET('/api/v1/notifications/unread-count');
        if (!response.ok) {
          throw authApiErrorFromResponse(error, response);
        }
        const raw = data?.count;
        return typeof raw === 'number' && Number.isFinite(raw) && raw >= 0 ? raw : 0;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async markAsRead(id): Promise<void> {
      try {
        const { error, response } = await client.POST(
          '/api/v1/notifications/{id}/read',
          { params: { path: { id } } },
        );
        if (!response.ok) {
          // 204 idempotente es el éxito; 404 NotificationNotFound uniforme
          // (la UI lo tolera: el feed se relee y el item desaparece/marca solo),
          // 409 NotificationInvalidTransition defensivo, 401/403 de sesión.
          throw authApiErrorFromResponse(error, response);
        }
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

// Instancia por defecto sobre el cliente de sesión compartido (única instancia,
// anti refresh concurrente; mismo patrón que incidents-api/users-api).
export const notificationsApi: NotificationsApi = createNotificationsApi(sessionApiClient);
