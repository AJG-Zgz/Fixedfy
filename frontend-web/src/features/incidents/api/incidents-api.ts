import { type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import { authApiErrorFromResponse, toAuthApiError } from '../../auth/api/auth-errors';
import { sessionApiClient } from '../../auth/api/session-client';

/**
 * Capa API del ticketing (spec 006 US-1…US-3, tarea T5 web). Tipada sobre el
 * cliente generado desde el contrato canónico de T8 (`/api/v1/incidents`,
 * `/api/v1/incidents/{id}`): NUNCA `fetch` suelto ni `any` (AGENTS §5). El
 * cuerpo viaja en kebab-case (`category-id`, `priority-id`, `page-size`,
 * `created-at`…); los QUERY params son `page`/`pageSize` según `listIncidents`
 * del schema (mismo patrón de `listUsers` de 003).
 *
 * Contrato verificado en `schema.ts` (T8, canónico, NO regenerar):
 * - `POST` → 201 + `Location: /api/v1/incidents/{id}` + `IncidentResponse`
 *   completo (`reference` tipo `INC-000001`, `status` tal como el VO: `Open`,
 *   `updated-at` null hasta 007). Errores: 400 `ValidationFailed` · 403
 *   `Forbidden`/`QuotaExceeded` · 422 `InvalidCategory`/`InvalidPriority` (D6,
 *   uniforme sin oráculo).
 * - `GET` lista → `{items, page, page-size}` SIN `description` (US-2) y el
 *   total SOLO en la cabecera `X-Total-Count` (no en el cuerpo).
 * - `GET` detalle → 200 con `description` (Markdown crudo, texto plano en UI —
 *   D2) · 404 `IncidentNotFound` uniforme (inexistente o de otro tenant).
 *
 * Todos los campos del response son opcionales en el schema (contrato
 * defensivo): la capa NO lanza ni normaliza huecos — la UI los pinta con
 * claves i18n de fallback. Los errores ProblemDetails se normalizan a
 * `AuthApiError` (código estable + status + fieldErrors) como en
 * taxonomy/users; ningún input (título/descripción) se copia al error: la
 * descripción puede contener PII (AGENTS §3).
 */

type IncidentResponse = components['schemas']['IncidentResponse'];
type IncidentListItemResponse = components['schemas']['IncidentListItemResponse'];

/** Item de lista SIN `description` (solo en el detalle, US-2). */
export type IncidentListItem = IncidentListItemResponse;
/** Incidente completo (crear 201 y detalle 200). */
export type IncidentDetail = IncidentResponse;

/** Límites del contrato de paginación (spec §5: defaults 1/20, techo 100). */
export const INCIDENTS_DEFAULT_PAGE_SIZE = 20;
export const INCIDENTS_MAX_PAGE_SIZE = 100;

export interface IncidentsListFilters {
  readonly page: number;
  readonly pageSize: number;
}

export interface IncidentsPageResult {
  readonly items: readonly IncidentListItem[];
  readonly page: number;
  readonly pageSize: number;
  /** Valor de la cabecera `X-Total-Count` (total del tenant; fallback: items). */
  readonly totalCount: number;
}

/** Input de alto nivel; en el cable viaja kebab (`category-id`/`priority-id`). */
export interface CreateIncidentInput {
  readonly title: string;
  readonly description: string;
  readonly categoryId: string;
  readonly priorityId: string;
}

export interface CreateIncidentResult {
  readonly incident: IncidentDetail;
  /**
   * Id de la incidencia creada: `incident.id` del 201 y, si el cuerpo viniera
   * sin él (contrato lo declara opcional), se extrae del encabezado `Location`.
   * Cadena vacía si ninguna fuente lo resuelve (la UI muestra el éxito sin
   * navegar al detalle).
   */
  readonly incidentId: string;
}

export interface IncidentsApi {
  readonly listIncidents: (filters: IncidentsListFilters) => Promise<IncidentsPageResult>;
  readonly createIncident: (input: CreateIncidentInput) => Promise<CreateIncidentResult>;
  readonly getIncident: (id: string) => Promise<IncidentDetail>;
}

/** Espejo de `parseTotalCount` (users-api, 003): cabecera o fallback ítems. */
function parseTotalCount(response: Response, fallback: number): number {
  const raw = response.headers.get('X-Total-Count');
  if (raw === null) {
    return fallback;
  }
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) && parsed >= 0 ? parsed : fallback;
}

/** `Location: /api/v1/incidents/{id}` → id (último segmento). '' si no aplica. */
function incidentIdFromLocation(response: Response): string {
  const location = response.headers.get('Location') ?? '';
  const match = /\/incidents\/([^/?#]+)/u.exec(location);
  return match?.[1] ?? '';
}

/** Construye la API de incidencias sobre el cliente generado (inyectable). */
export function createIncidentsApi(client: ApiClient): IncidentsApi {
  return {
    async listIncidents(filters): Promise<IncidentsPageResult> {
      try {
        const { data, error, response } = await client.GET('/api/v1/incidents', {
          params: { query: { page: filters.page, pageSize: filters.pageSize } },
        });
        if (!response.ok) {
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

    async createIncident(input): Promise<CreateIncidentResult> {
      try {
        const { data, error, response } = await client.POST('/api/v1/incidents', {
          body: {
            title: input.title,
            description: input.description,
            'category-id': input.categoryId,
            'priority-id': input.priorityId,
          },
        });
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        const bodyId = data.id?.trim() ?? '';
        return {
          incident: data,
          incidentId: bodyId !== '' ? bodyId : incidentIdFromLocation(response),
        };
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async getIncident(id): Promise<IncidentDetail> {
      try {
        const { data, error, response } = await client.GET('/api/v1/incidents/{id}', {
          params: { path: { id } },
        });
        if (!response.ok || data === undefined) {
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },
  };
}

// Instancia por defecto sobre el cliente de sesión compartido (única instancia,
// anti refresh concurrente; mismo patrón que users-api/taxonomy-api).
export const incidentsApi: IncidentsApi = createIncidentsApi(sessionApiClient);
