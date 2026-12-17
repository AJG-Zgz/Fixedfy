/**
 * Códigos estables del contrato de incidencias (spec 006 §5/§6) que la UI web
 * puede recibir, verificados contra `TenancyProblemWriter` + `IncidentTexts` de
 * T4/T8: `InvalidCategory`/`InvalidPriority` (422 uniforme sin oráculo — D6),
 * `IncidentNotFound` (404 uniforme, inexistente o de otro tenant — US-3),
 * `QuotaExceeded` (403 de `IQuotaGuard.AllowCreateTicket`, reuso del mapeo de
 * 001), `Forbidden`/`NoActiveMembership` (403 de gates/permisos de 003) y
 * `ValidationFailed` (400 de forma; también el fallback de `authApiErrorFrom-
 * Response` cuando un 400 llega sin `code`). `BadRequest` es el alias defensivo
 * para un 400 cuyo ProblemDetails trajera literalmente ese código (escritorio
 * ASP.NET sin `TenancyProblemWriter`, p. ej. detrás de un proxy); la UI lo
 * traduce igual que una petición malformada. `NetworkError`/`Unknown` son del
 * cliente: nunca se muestra texto técnico al usuario.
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
  'NetworkError',
  'Unknown',
] as const;

export type IncidentErrorCode = (typeof INCIDENT_ERROR_CODES)[number];

const KNOWN_CODES: ReadonlySet<string> = new Set<string>(INCIDENT_ERROR_CODES);

/** Clave i18n (raíz `incident.errors.*`) para cualquier código del server. */
export function incidentErrorKey(code: string): string {
  return KNOWN_CODES.has(code) ? `incident.errors.${code}` : 'incident.errors.Unknown';
}
