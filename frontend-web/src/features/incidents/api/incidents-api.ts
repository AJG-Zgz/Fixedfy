import { type ApiClient } from '../../../api-client';
import type { components } from '../../../api-client/schema';
import type { IncidentTransitionTarget } from '../lib/incident-actions';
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
 *
 * Spec 007 (T5, contrato vivo de T4/T4c — schema YA regenerado, NO tocar):
 * `transitionIncident` (200 `IncidentStateResponse`; `to` kebab en el body,
 * `status` VO literal en la respuesta), `assignIncident` (XOR estricto: o
 * `auto:true` o `assignee-id`; 200 `IncidentStateResponse`) y
 * `addIncidentComment` (200 `body` + `'is-internal'` kebab; 201
 * `IncidentCommentResponse` + `Location`). El detalle 200 pasa a tiparse con
 * `IncidentDetailResponse` (assignación + conversación + timeline) y el 201 de
 * creación conserva `IncidentResponse`.
 *
 * Spec 008 (T5, contrato vivo de T4 — fixture canónico `907259E1…`, schema NO
 * regenerar): `uploadIncidentAttachment` (multipart con UN part `file` binario;
 * 201 + `Location` + `UploadAttachmentResponse`; errores cortos del writer
 * `AttachmentTooLarge` 413 / `AttachmentInvalidType` 415 / `AttachmentInvalidSize`
 * 422 / `UploadForbidden` 403, además de los reusados `InvalidTransition` 409,
 * `QuotaExceeded` 403, `IncidentNotFound` 404 y `ValidationFailed` 400) y
 * `downloadIncidentAttachment` (`parseAs: 'blob'` — el binario NUNCA se
 * interpreta; la `storageKey` jamás aparece en el contrato, Enmienda 1: la
 * descarga va por `/incidents/{id}/attachments/{attachmentId}`). El detalle 200
 * incorpora `attachments` (ítems = cuerpo del 201 sin `incident-id`, DESC).
 */

type IncidentResponse = components['schemas']['IncidentResponse'];
type IncidentListItemResponse = components['schemas']['IncidentListItemResponse'];
type IncidentDetailResponse = components['schemas']['IncidentDetailResponse'];
type IncidentStateResponse = components['schemas']['IncidentStateResponse'];
type IncidentCommentResponse = components['schemas']['IncidentCommentResponse'];
type IncidentCommentItemResponse = components['schemas']['IncidentCommentItemResponse'];
type IncidentTimelineEntryResponse = components['schemas']['IncidentTimelineEntryResponse'];
type UploadAttachmentResponse = components['schemas']['UploadAttachmentResponse'];
type AttachmentItemResponse = components['schemas']['AttachmentItemResponse'];

/** Item de lista SIN `description` (solo en el detalle, US-2). */
export type IncidentListItem = IncidentListItemResponse;
/** Cuerpo del 201 de creación (006; sin conversación/timeline). */
export type IncidentCreated = IncidentResponse;
/** Detalle canónico 200 (007: +asignación, conversación, timeline filtrados por permiso). */
export type IncidentDetail = IncidentDetailResponse;
/** Cuerpo 200 de transition/assign (la incidencia YA mutada, sin comments/timeline). */
export type IncidentState = IncidentStateResponse;
/** Comentario creado (201). */
export type IncidentCommentCreated = IncidentCommentResponse;
/** Comentario de la conversación en el detalle (internos ya filtrados, D9). */
export type IncidentCommentItem = IncidentCommentItemResponse;
/** Entrada del timeline (proyección del AuditLog, D4). */
export type IncidentTimelineEntry = IncidentTimelineEntryResponse;
/** Cuerpo del 201 de subida de adjunto (008; incluye `incident-id`). */
export type IncidentAttachmentCreated = UploadAttachmentResponse;
/** Adjunto en `attachments` del detalle (008 US-3; sin `incident-id`, sin StorageKey). */
export type IncidentAttachmentItem = AttachmentItemResponse;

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
  readonly incident: IncidentCreated;
  /**
   * Id de la incidencia creada: `incident.id` del 201 y, si el cuerpo viniera
   * sin él (contrato lo declara opcional), se extrae del encabezado `Location`.
   * Cadena vacía si ninguna fuente lo resuelve (la UI muestra el éxito sin
   * navegar al detalle).
   */
  readonly incidentId: string;
}

/** Input de asignación: XOR en el cable (los dos campos a la vez o ninguno → 400). */
export interface AssignIncidentInput {
  /** Manual: id de member Agent/TenantAdmin ACTIVO del tenant (self-assignment ok). */
  readonly assigneeId?: string;
  /** `true` → round-robin entre Agents activos (D3). */
  readonly auto?: boolean;
}

/** Input de comentario; `isInternal: false` (o no holder) viaja sin marca efectiva. */
export interface AddIncidentCommentInput {
  readonly body: string;
  readonly isInternal: boolean;
}

export interface IncidentsApi {
  readonly listIncidents: (filters: IncidentsListFilters) => Promise<IncidentsPageResult>;
  readonly createIncident: (input: CreateIncidentInput) => Promise<CreateIncidentResult>;
  readonly getIncident: (id: string) => Promise<IncidentDetail>;
  readonly transitionIncident: (id: string, to: IncidentTransitionTarget) => Promise<IncidentState>;
  readonly assignIncident: (id: string, input: AssignIncidentInput) => Promise<IncidentState>;
  readonly addIncidentComment: (
    id: string,
    input: AddIncidentCommentInput,
  ) => Promise<IncidentCommentCreated>;
  readonly uploadIncidentAttachment: (
    id: string,
    file: File,
  ) => Promise<IncidentAttachmentCreated>;
  readonly downloadIncidentAttachment: (id: string, attachmentId: string) => Promise<Blob>;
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

    async transitionIncident(id, to): Promise<IncidentState> {
      try {
        const { data, error, response } = await client.POST(
          '/api/v1/incidents/{id}/transition',
          { params: { path: { id } }, body: { to } },
        );
        if (!response.ok || data === undefined) {
          // 409 InvalidTransition (máquina/carrera/D8) · 403 TransitionForbidden
          // (matriz D2) · 404 uniforme · 400 InvalidTargetStatus/ValidationFailed.
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async assignIncident(id, input): Promise<IncidentState> {
      // XOR estricto en el cable: `auto` solo viaja si es true; si no, el cuerpo
      // es puramente manual. Mandar los dos campos (o ninguno) sería 400 propio.
      const body =
        input.auto === true
          ? { auto: true }
          : { 'assignee-id': input.assigneeId ?? '' };
      try {
        const { data, error, response } = await client.POST(
          '/api/v1/incidents/{id}/assign',
          { params: { path: { id } }, body },
        );
        if (!response.ok || data === undefined) {
          // 409 AlreadyAssigned · 422 InvalidAssignee/EmptyAgentPool · 403
          // Forbidden/AssignForbidden · 404 uniforme · 400 XOR/ValidationFailed.
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async addIncidentComment(id, input): Promise<IncidentCommentCreated> {
      try {
        const { data, error, response } = await client.POST(
          '/api/v1/incidents/{id}/comments',
          {
            params: { path: { id } },
            body: { body: input.body, 'is-internal': input.isInternal },
          },
        );
        if (!response.ok || data === undefined) {
          // 201 + Location; 409 InvalidTransition (D8) · 403
          // InternalCommentForbidden (D9) · 404 uniforme · 400 de forma.
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async uploadIncidentAttachment(id, file): Promise<IncidentAttachmentCreated> {
      // D8: `multipart/form-data` con EXACTAMENTE un part `file` (el filename
      // del part viaja tal cual; el backend lo sanea). openapi-typescript
      // serializa `Format: binary` como `string`, así que el tipo generado del
      // requestBody (`{ file: string }`) NO puede contener el `File` real: el
      // patrón documentado de openapi-fetch es `body` (placeholder tipado,
      // obligatorio en el tipo) + `bodySerializer` por request que devuelve el
      // `FormData` — openapi-fetch lo pasa tal cual y OMITE el Content-Type
      // para que el navegador fije `multipart/form-data; boundary=…` (nunca
      // `fetch` suelto: seguimos sobre el cliente generado, AGENTS §5).
      const form = new FormData();
      form.append('file', file, file.name);
      try {
        const { data, error, response } = await client.POST(
          '/api/v1/incidents/{id}/attachments',
          {
            params: { path: { id } },
            body: { file: '' },
            bodySerializer: () => form,
          },
        );
        if (!response.ok || data === undefined) {
          // 201 + Location; 409 InvalidTransition (Closed, D2) · 413
          // AttachmentTooLarge · 415 AttachmentInvalidType · 422
          // AttachmentInvalidSize · 403 UploadForbidden/QuotaExceeded · 404
          // uniforme · 400 de forma (sin part único "file").
          throw authApiErrorFromResponse(error, response);
        }
        return data;
      } catch (cause) {
        throw toAuthApiError(cause);
      }
    },

    async downloadIncidentAttachment(id, attachmentId): Promise<Blob> {
      // Blob opaco (patrón privacy-api `parseAs: 'blob'`): el contenido NUNCA se
      // interpreta aquí — la UI lo usa como object-URL para preview/descarga.
      // 404 uniforme `IncidentNotFound` (adjunto ajeno/invisible, sin oráculo;
      // la storageKey jamás entra en el URL, Enmienda 1).
      try {
        const { data, error, response } = await client.GET(
          '/api/v1/incidents/{id}/attachments/{attachmentId}',
          { params: { path: { id, attachmentId } }, parseAs: 'blob' },
        );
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
