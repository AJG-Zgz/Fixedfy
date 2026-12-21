import type { components } from '@/api-client/schema';

/**
 * Errores normalizados del feature ticketing (spec 006 §7 / D4). Mismo patrón
 * que `features/auth/auth-errors.ts` (spec 004): clase propia + `code` estable
 * del ProblemDetails + traducción vía i18n `incident.errors.*`. Nunca viajan
 * PII ni contenido del cuerpo: solo código, status y claves de campo.
 *
 * Los códigos de salida del backend (006 T2–T4) son: `InvalidCategory`,
 * `InvalidPriority`, `IncidentNotFound`, `QuotaExceeded` y `ValidationFailed`.
 * Spec 007 (T4/T4a) añade los del ciclo de vida, en la forma CORTA que emite el
 * `TenancyProblemWriter` como `ProblemDetails.code` (el prefijo `Incident.` del
 * error de Domain NO viaja al cliente): `TransitionForbidden`/`InvalidTransition`
 * · `AlreadyAssigned`/`InvalidAssignee`/`EmptyAgentPool` ·
 * `InternalCommentForbidden`/`InvalidTargetStatus`. Spec 008 (T4, adjuntos)
 * añade `UploadForbidden` (403 de permiso en la subida) y los códigos CON
 * PUNTO del bloque File (`Attachment.TooLarge`/`Attachment.InvalidType`/
 * `Attachment.InvalidSize`: el `TenancyProblemWriter` los emite literales; la
 * clave i18n correspondiente viaja anidada bajo `incident.errors.Attachment.*`
 * porque i18next usa `.` como separador de clave). El 409 de subida llega como
 * `InvalidTransition` (D2) y el 404 como `IncidentNotFound` (uniforme), ya
 * listados. `SessionExpired`/`Forbidden`
 * (403 genérico de la política de Api para assign/comments)/`NetworkError`/
 * `Unknown` son de fallback local para no mostrar nunca un mensaje técnico al
 * usuario. El 401 real se gestiona antes en el api-client (ciclo refresh
 * single-flight de 002); si persiste, la sesión caducó y el `SessionGate`
 * redirige a `/login`.
 */
export const TICKETING_ERROR_CODES = [
  'InvalidCategory',
  'InvalidPriority',
  'IncidentNotFound',
  'QuotaExceeded',
  'ValidationFailed',
  // Spec 007 §5/§8 — ciclo de vida (transición / asignación / comentarios).
  'TransitionForbidden',
  'InvalidTransition',
  'InvalidTargetStatus',
  'AlreadyAssigned',
  'InvalidAssignee',
  'EmptyAgentPool',
  'InternalCommentForbidden',
  // Spec 008 §5 — adjuntos (subida/descarga). `Attachment.*` llegan con punto
  // en el ProblemDetails (emisión literal del backend, T4).
  'UploadForbidden',
  'Attachment.TooLarge',
  'Attachment.InvalidType',
  'Attachment.InvalidSize',
  // Fallbacks locales (nunca texto del servidor en la UI).
  'SessionExpired',
  'Forbidden',
  'NetworkError',
  'Unknown',
] as const;

export type TicketingErrorCode = (typeof TICKETING_ERROR_CODES)[number];

const KNOWN_TICKETING_ERROR_CODES: ReadonlySet<string> = new Set(TICKETING_ERROR_CODES);

/** Clave i18n para el código estable (nunca texto del servidor en la UI). */
export function ticketingErrorKey(code: string): string {
  return KNOWN_TICKETING_ERROR_CODES.has(code)
    ? `incident.errors.${code}`
    : 'incident.errors.Unknown';
}

/** Campos del formulario de creación que pueden recibir un error de servidor. */
export type IncidentField = 'title' | 'description' | 'category' | 'priority';

type ProblemDetails = components['schemas']['ProblemDetails'];

export interface TicketingApiErrorInit {
  readonly code: string;
  readonly status: number;
  readonly fieldErrors?: Readonly<Record<string, readonly string[]>>;
}

/**
 * Error normalizado de la capa ticketing. No contiene descripción, emails ni
 * tokens: solo el código estable, el status y las claves de campo del 400.
 */
export class TicketingApiError extends Error {
  readonly code: string;
  readonly status: number;
  readonly fieldErrors: Readonly<Record<string, readonly string[]>>;

  constructor(init: TicketingApiErrorInit) {
    super(`Ticketing request failed (${String(init.status)} ${init.code})`);
    this.name = 'TicketingApiError';
    this.code = init.code;
    this.status = init.status;
    this.fieldErrors = init.fieldErrors ?? {};
  }
}

function fallbackCodeForStatus(status: number): string {
  switch (status) {
    case 400:
      return 'ValidationFailed';
    case 401:
      return 'SessionExpired';
    case 403:
      return 'Forbidden';
    case 404:
      // El contrato siempre trae `IncidentNotFound`; el fallback es defensivo
      // ante un proxy sin cuerpo JSON. No revela existencia (404 uniforme).
      return 'IncidentNotFound';
    case 409:
      // Spec 007: el 409 del ciclo de vida es conflicto de estado (`InvalidTransition`
      // máquina D5 / perdedora de carrera / comentario en Closed, D8) o
      // `AlreadyAssigned` (D7). En 008 la subida en `Closed` (D2) comparte
      // `InvalidTransition`. Sin cuerpo utilizable se degrada al más genérico
      // de conflicto (nunca revela cuál, coherente con el 404 uniforme).
      return 'InvalidTransition';
    case 413:
      // Spec 008 D3: fichero > 10 MB (corte temprano por Content-Length).
      return 'Attachment.TooLarge';
    case 415:
      // Spec 008 D3: MIME fuera de allowlist o magic bytes no confirmadas.
      return 'Attachment.InvalidType';
    case 422:
      // Regla de negocio de asignación sin oráculo (InvalidAssignee/EmptyAgentPool).
      return 'InvalidAssignee';
    default:
      return 'Unknown';
  }
}

/** Normaliza el `error` de openapi-fetch + la `Response` a `TicketingApiError`. */
export function ticketingErrorFromResponse(
  problem: ProblemDetails | undefined,
  response: Response,
): TicketingApiError {
  // Defensa en runtime: un proxy/WAF puede devolver texto no JSON con 4xx.
  const rawCode: unknown = problem?.code;
  const bodyCode = typeof rawCode === 'string' ? rawCode.trim() : '';
  const code = bodyCode !== '' ? bodyCode : fallbackCodeForStatus(response.status);

  return new TicketingApiError({
    code,
    status: response.status,
    fieldErrors: problem?.errors ?? {},
  });
}

/** Cualquier fallo de red/parseo se convierte en `NetworkError` sin filtrar detalles. */
export function toTicketingError(cause: unknown): TicketingApiError {
  return cause instanceof TicketingApiError
    ? cause
    : new TicketingApiError({ code: 'NetworkError', status: 0 });
}

/** True solo para la cuota de billing (banner dedicado; resto de 403 = permiso). */
export function isQuotaExceededError(error: TicketingApiError): boolean {
  return error.status === 403 && error.code === 'QuotaExceeded';
}

/**
 * 422 del contrato (US-1): qué selector debe mostrar el mensaje. Misma clave
 * para inexistente/ajena/inactiva (respuesta uniforme, sin oráculo; D6).
 */
export function incidentFieldForErrorCode(code: string): IncidentField | null {
  if (code === 'InvalidCategory') {
    return 'category';
  }
  if (code === 'InvalidPriority') {
    return 'priority';
  }
  return null;
}

/**
 * Claves de campo del 400 FluentValidation → campo local. El backend puede
 * reportar `title`, `Title`, `category-id`, `CategoryId`… según la capa; se
 * normaliza sin asumir forma exacta (los valores del problema nunca se
 * muestran: solo marcan el campo con un mensaje i18n genérico).
 */
const SERVER_FIELD_ALIASES: Readonly<Record<string, IncidentField>> = {
  title: 'title',
  incidenttitle: 'title',
  description: 'description',
  incidentdescription: 'description',
  category: 'category',
  'category-id': 'category',
  categoryid: 'category',
  priority: 'priority',
  'priority-id': 'priority',
  priorityid: 'priority',
};

export function incidentFieldForServerKey(key: string): IncidentField | null {
  const lower = key.trim().toLowerCase();
  const dashed = lower.replace(/[\s_]+/gu, '-');
  const compact = dashed.replace(/-/gu, '');
  return SERVER_FIELD_ALIASES[dashed] ?? SERVER_FIELD_ALIASES[compact] ?? null;
}

/** Campos que el servidor rechazó con 400 (para subrayar inputs, no mostrar texto crudo). */
export function rejectedFieldsFromError(error: TicketingApiError): IncidentField[] {
  const fields = new Set<IncidentField>();
  for (const key of Object.keys(error.fieldErrors)) {
    const field = incidentFieldForServerKey(key);
    if (field !== null) {
      fields.add(field);
    }
  }
  return [...fields];
}
