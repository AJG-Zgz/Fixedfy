import { createApiClient, type FixedfyApiClient } from '@/api-client';
import { resolveApiBaseUrl } from '@/api-client/config';
import type { components } from '@/api-client/schema';

import { clampPage, clampPageSize, parseTotalCount } from './pagination';
import { ticketingErrorFromResponse, toTicketingError } from './ticketing-errors';

/**
 * Capa API del feature ticketing (spec 006 §7, tarea T6; US-1…US-3). Tipada
 * sobre el cliente generado desde el fixture canónico de T8 (`schema.ts`,
 * NO regenerar): NUNCA `fetch` suelto ni `any` (AGENTS.md §5). El cuerpo viaja
 * kebab-case (`category-id`, `priority-id`, `page-size`…); los QUERY params de
 * paginación son `page`/`pageSize` según `listIncidents` del contrato (mismo
 * criterio que la web en T5).
 *
 * Límites de paginación aplicados ANTES de enviar (`pagination.ts`: defaults
 * 1/20, techo 100): el cliente móvil nunca provoca un 400 propio por página
 * fuera de rango; el backend sigue siendo la autoridad (US-2).
 *
 * Errores: todo no-2xx se normaliza a `TicketingApiError` (código estable +
 * status + claves de campo del 400). Ningún input viaja al error y ningún
 * cuerpo crudo se guarda: la descripción puede contener PII (AGENTS.md §3).
 */

type IncidentListItemResponse = components['schemas']['IncidentListItemResponse'];
type IncidentResponse = components['schemas']['IncidentResponse'];
type IncidentDetailResponse = components['schemas']['IncidentDetailResponse'];
type IncidentStateResponse = components['schemas']['IncidentStateResponse'];
type IncidentCommentResponse = components['schemas']['IncidentCommentResponse'];
type TransitionIncidentRequest = components['schemas']['TransitionIncidentRequest'];
type AssignIncidentRequest = components['schemas']['AssignIncidentRequest'];
type AddIncidentCommentRequest = components['schemas']['AddIncidentCommentRequest'];
type CreateIncidentRequest = components['schemas']['CreateIncidentRequest'];
type CategoryResponse = components['schemas']['CategoryResponse'];
type PriorityResponse = components['schemas']['PriorityResponse'];

/** Item de lista SIN `description` (el Markdown solo en el detalle, US-2). */
export type IncidentListItem = IncidentListItemResponse;
/**
 * Incidente completo del detalle (200 de `GET /{id}`): cuerpo base + ciclo de
 * vida (`assigned-to`/`assigned-at`) + conversación + timeline (spec 007 T4). El
 * alta (201) sigue devolviendo `IncidentResponse` (sin comments/timeline), pero
 * es estructuralmente assignable: todos los campos del detalle son opcionales.
 */
export type IncidentDetail = IncidentDetailResponse;
/** Cuerpo 200 de `POST /transition` y `POST /assign`: la incidencia ya mutada. */
export type IncidentState = IncidentStateResponse;
/** 201 de `POST /comments`. */
export type IncidentComment = IncidentCommentResponse;
/** Entrada del timeline proyectada (proyección del AuditLog, D4). */
export type IncidentTimelineEntry = components['schemas']['IncidentTimelineEntryResponse'];
/** Comentario de la conversación en el detalle (D9 ya filtrado por el backend). */
export type IncidentCommentItem = components['schemas']['IncidentCommentItemResponse'];

/**
 * `to` del contrato: estado destino kebab-case EXACTO (máquina D5; `Closed`
 * terminal). coincide con `LifecycleActionDescriptor.target` de
 * `incident-lifecycle.ts`.
 */
export type TransitionTarget = 'open' | 'in-progress' | 'resolved' | 'closed';

/**
 * Entrada de asignación (XOR en el cable: `assignee-id` O `auto`, nunca ambos ni
 * ninguno → 400). `auto` = round-robin entre Agents activos (D3); `manual` =
 * id de un Agent/Admin activo del tenant.
 */
export type AssignInput =
  | { readonly mode: 'auto' }
  | { readonly mode: 'manual'; readonly assigneeId: string };

/** Input de un comentario: body + marca interno (D9). */
export interface AddCommentInput {
  readonly body: string;
  readonly isInternal: boolean;
}

export interface IncidentsListFilters {
  readonly page: number;
  readonly pageSize: number;
}

/** Envolvente normalizada del `GET /api/v1/incidents` (US-2). */
export interface IncidentsPage {
  readonly items: readonly IncidentListItem[];
  readonly page: number;
  readonly pageSize: number;
  /**
   * Total del tenant desde `X-Total-Count`; `null` si la cabecera falta o no es
   * un entero ≥0 (proxy que la recorta). La UI degrada a paginación heurística
   * (`pagination.hasNextIncidentPage`), nunca a un total inventado.
   */
  readonly totalCount: number | null;
}

/** Input de alto nivel; en el cable viaja kebab (`category-id`/`priority-id`). */
export interface CreateIncidentInput {
  readonly title: string;
  readonly description: string;
  readonly categoryId: string;
  readonly priorityId: string;
}

export interface CreateIncidentResult {
  readonly incident: IncidentResponse;
  /**
   * Id de la creada: `incident.id` del 201 y, si el cuerpo viniera sin él
   * (contrato defensivo), se extrae de la cabecera `Location`. Cadena vacía si
   * ninguna fuente lo resuelve (la UI vuelve a la lista sin navegar al detalle).
   */
  readonly incidentId: string;
}

export interface TicketingApi {
  readonly listIncidents: (filters: IncidentsListFilters) => Promise<IncidentsPage>;
  readonly getIncident: (id: string) => Promise<IncidentDetail>;
  readonly createIncident: (input: CreateIncidentInput) => Promise<CreateIncidentResult>;
  readonly listCategories: () => Promise<readonly CategoryResponse[]>;
  readonly listPriorities: () => Promise<readonly PriorityResponse[]>;
  /**
   * `POST /incidents/{id}/transition {to}` (spec 007 US-1). `to` kebab EXACTO
   * (D5). Errores normalizados: 403 `TransitionForbidden` · 409
   * `Incident.InvalidTransition` · 400 `InvalidTargetStatus` · 404. Devuelve el
   * estado mutado (`IncidentStateResponse`, sin comments/timeline).
   */
  readonly transitionIncident: (id: string, to: TransitionTarget) => Promise<IncidentState>;
  /**
   * `POST /incidents/{id}/assign` (US-2, XOR `assignee-id`|`auto`). Errores:
   * 403 · 409 `AlreadyAssigned` · 422 `InvalidAssignee`/`EmptyAgentPool` · 404.
   */
  readonly assignIncident: (id: string, input: AssignInput) => Promise<IncidentState>;
  /**
   * `POST /incidents/{id}/comments {body, is-internal?}` (US-3). Errores: 403
   * `InternalCommentForbidden` · 409 (D8, en `Closed`) · 400 (vacío/>5.000) · 404.
   */
  readonly addComment: (id: string, input: AddCommentInput) => Promise<IncidentComment>;
}

/** `Location: /api/v1/incidents/{id}` → id (último segmento). '' si no aplica. */
function incidentIdFromLocation(response: Response): string {
  const location = response.headers.get('Location') ?? '';
  const match = /\/incidents\/([^/?#]+)/iu.exec(location);
  return match?.[1] ?? '';
}

/** Construye la API del feature sobre el cliente generado (inyectable en tests). */
export function createTicketingApi(client: FixedfyApiClient): TicketingApi {
  return {
    async listIncidents(filters: IncidentsListFilters): Promise<IncidentsPage> {
      const page = clampPage(filters.page);
      const pageSize = clampPageSize(filters.pageSize);
      try {
        const { data, error, response } = await client.GET('/api/v1/incidents', {
          params: { query: { page, pageSize } },
        });
        if (!response.ok) {
          throw ticketingErrorFromResponse(error, response);
        }
        const items = Array.isArray(data?.items) ? data.items : [];
        return {
          items,
          page: typeof data?.page === 'number' ? data.page : page,
          pageSize: typeof data?.['page-size'] === 'number' ? data['page-size'] : pageSize,
          totalCount: parseTotalCount(response.headers.get('X-Total-Count')),
        };
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },

    async getIncident(id: string): Promise<IncidentDetail> {
      try {
        const { data, error, response } = await client.GET('/api/v1/incidents/{id}', {
          params: { path: { id } },
        });
        if (!response.ok || data === undefined) {
          throw ticketingErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },

    async createIncident(input: CreateIncidentInput): Promise<CreateIncidentResult> {
      try {
        const body: CreateIncidentRequest = {
          title: input.title,
          description: input.description,
          'category-id': input.categoryId,
          'priority-id': input.priorityId,
        };
        const { data, error, response } = await client.POST('/api/v1/incidents', { body });
        if (!response.ok || data === undefined) {
          // 400 ValidationFailed · 403 Forbidden/QuotaExceeded · 422
          // InvalidCategory/InvalidPriority (uniforme sin oráculo, D6).
          throw ticketingErrorFromResponse(error, response);
        }
        const bodyId = data.id?.trim() ?? '';
        return {
          incident: data,
          incidentId: bodyId !== '' ? bodyId : incidentIdFromLocation(response),
        };
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },

    async listCategories(): Promise<readonly CategoryResponse[]> {
      try {
        const { data, error, response } = await client.GET('/api/v1/categories');
        if (!response.ok) {
          throw ticketingErrorFromResponse(error, response);
        }
        return Array.isArray(data) ? data : [];
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },

    async listPriorities(): Promise<readonly PriorityResponse[]> {
      try {
        const { data, error, response } = await client.GET('/api/v1/priorities');
        if (!response.ok) {
          throw ticketingErrorFromResponse(error, response);
        }
        return Array.isArray(data) ? data : [];
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },

    async transitionIncident(id: string, to: TransitionTarget): Promise<IncidentState> {
      try {
        const body: TransitionIncidentRequest = { to };
        const { data, error, response } = await client.POST(
          '/api/v1/incidents/{id}/transition',
          { params: { path: { id } }, body },
        );
        if (!response.ok || data === undefined) {
          // 403 TransitionForbidden · 409 InvalidTransition · 400
          // InvalidTargetStatus · 404 (uniforme). El código estable viaja en el
          // ProblemDetails; la UI lo traduce por `incident.errors.*`.
          throw ticketingErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },

    async assignIncident(id: string, input: AssignInput): Promise<IncidentState> {
      try {
        // XOR estricto en el cable (contrato T4): `auto` O `assignee-id`, nunca
        // ambos ni ninguno (otro caso → 400 ValidationFailed). Bajo
        // exactOptionalPropertyTypes se construye solo la variante activa.
        const body: AssignIncidentRequest =
          input.mode === 'auto' ? { auto: true } : { 'assignee-id': input.assigneeId };
        const { data, error, response } = await client.POST('/api/v1/incidents/{id}/assign', {
          params: { path: { id } },
          body,
        });
        if (!response.ok || data === undefined) {
          // 403 · 409 AlreadyAssigned · 422 InvalidAssignee/EmptyAgentPool · 404.
          throw ticketingErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },

    async addComment(id: string, input: AddCommentInput): Promise<IncidentComment> {
      try {
        const body: AddIncidentCommentRequest =
          input.isInternal === true ? { body: input.body, 'is-internal': true } : { body: input.body };
        const { data, error, response } = await client.POST(
          '/api/v1/incidents/{id}/comments',
          { params: { path: { id } }, body },
        );
        if (!response.ok || data === undefined) {
          // 403 InternalCommentForbidden · 409 (D8, en Closed) · 400 (vacío/>5.000)
          // · 404.
          throw ticketingErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toTicketingError(cause);
      }
    },
  };
}

/**
 * Cliente único del feature con la URL validada por configuración y cookies de
 * sesión (`credentials: 'include'`): el ciclo 401→refresh→reintento y la
 * expiración de sesión los gestiona `createApiClient` + el puente de 002/004
 * (patrón exacto de `features/auth/auth-api.ts`).
 */
const defaultClient = createApiClient({ baseUrl: resolveApiBaseUrl() });

export const ticketingApi: TicketingApi = createTicketingApi(defaultClient);
