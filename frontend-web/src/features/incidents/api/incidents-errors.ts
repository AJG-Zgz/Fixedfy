/**
 * Códigos estables del contrato de incidencias (specs 006 §5/§6 y 007 §5) que
 * la UI web puede recibir, verificados contra `TenancyProblemWriter` +
 * `IncidentTexts` de T4/T8 (el writer EMITE el código corto, sin el prefijo
 * `Incident.` del Error de Domain): además de los de 006 —
 * `InvalidCategory`/`InvalidPriority` (422 uniforme sin oráculo — D6),
 * `IncidentNotFound` (404 uniforme, inexistente o de otro tenant — US-3),
 * `QuotaExceeded` (403 de `IQuotaGuard.AllowCreateTicket`, reuso del mapeo de
 * 001), `Forbidden`/`NoActiveMembership` (403 de gates/permisos de 003) y
 * `ValidationFailed` (400 de forma; también el fallback de `authApiErrorFrom-
 * Response` cuando un 400 llega sin `code`)—, 007 añade: `InvalidTransition`
 * (409: máquina D5, perdedora de carrera paralela o comentario en Closed D8),
 * `AlreadyAssigned` (409 D7), `InvalidAssignee`/`EmptyAgentPool` (422 sin
 * oráculo), `TransitionForbidden`/`AssignForbidden`/`InternalCommentForbidden`
 * (403 de matriz D2/permisos D9) e `InvalidTargetStatus` (400 defensivo: el
 * validador lo anticipa; la UI solo envía targets del catálogo). `BadRequest`
 * es el alias defensivo para un 400 cuyo ProblemDetails trajera literalmente
 * ese código (escritorio ASP.NET sin `TenancyProblemWriter`, p. ej. detrás de
 * un proxy); la UI lo traduce igual que una petición malformada.
 * `NetworkError`/`Unknown` son del cliente: nunca se muestra texto técnico al
 * usuario.
 */
export const INCIDENT_ERROR_CODES = [
  'Forbidden',
  'QuotaExceeded',
  'InvalidCategory',
  'InvalidPriority',
  'IncidentNotFound',
  'ValidationFailed',
  'BadRequest',
  'NoActiveMembership',
  'InvalidTransition',
  'AlreadyAssigned',
  'InvalidAssignee',
  'EmptyAgentPool',
  'TransitionForbidden',
  'AssignForbidden',
  'InternalCommentForbidden',
  'InvalidTargetStatus',
  'NetworkError',
  'Unknown',
] as const;

export type IncidentErrorCode = (typeof INCIDENT_ERROR_CODES)[number];

const KNOWN_CODES: ReadonlySet<string> = new Set<string>(INCIDENT_ERROR_CODES);

/** Clave i18n (raíz `incident.errors.*`) para cualquier código del server. */
export function incidentErrorKey(code: string): string {
  return KNOWN_CODES.has(code) ? `incident.errors.${code}` : 'incident.errors.Unknown';
}
