/**
 * Presentación del `status` del contrato (spec 006 §7, espejo del helper web
 * `incidentStatusLabelKey` de T5). Desviación menor ratificada con T4: el VO
 * emite el literal `Open` (la spec ilustrativa decía `open`).
 *
 * Spec 007 §7 (T6): `IncidentStatus` se extiende con la máquina D5
 * (`InProgress`, `Resolved`, `Closed`). La UI deriva `incident.status.<valor>`
 * y cae a `incident.status.unknown` para estados aún no traducidos — el literal
 * crudo del contrato no se pinta nunca sin clave i18n. El VO emite PascalCase
 * (`Open`/`InProgress`/`Resolved`/`Closed`); el cable de la API usa kebab-case
 * solo en el `to` de la transición (ver `incident-lifecycle.ts`).
 */
export const INCIDENT_STATUSES = ['Open', 'InProgress', 'Resolved', 'Closed'] as const;
export type IncidentStatusValue = (typeof INCIDENT_STATUSES)[number];

/** Clave i18n para cualquier valor de `status` (incluidos huecos del contrato). */
export function incidentStatusLabelKey(status: string | null | undefined): string {
  const value = typeof status === 'string' ? status.trim() : '';
  const known = (INCIDENT_STATUSES as readonly string[]).includes(value);
  return known ? `incident.status.${value}` : 'incident.status.unknown';
}
