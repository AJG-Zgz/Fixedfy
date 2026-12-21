import { z } from 'zod';

/**
 * Reglas de presentación y forma compartidas del feature incidents (spec 006
 * §6). Espejo local de las reglas de forma de los VOs (`IncidentTitle` 1..150
 * trim; `IncidentDescription` 1..10.000 SIN trim — espacios significativos en
 * Markdown): UX inmediata, no autoridad — el backend revalida con Fluent-
 * Validation + Domain y responde `400 ValidationFailed` (mismo patrón que
 * `taxonomy-form.ts` de 005). Los mensajes son CLAVES i18n (`t()` en la UI).
 */

/** `IncidentTitle`: 1..150 tras trim (VO normaliza; el output zod ya va trim). */
export const INCIDENT_TITLE_MAX_LENGTH = 150;

/** `IncidentDescription`: 1..10.000 sin trim (D2: Markdown, espacios cuentan). */
export const INCIDENT_DESCRIPTION_MAX_LENGTH = 10_000;

export const incidentTitleField = z
  .string()
  .trim()
  .min(1, { error: 'incident.validation.titleRequired' })
  .max(INCIDENT_TITLE_MAX_LENGTH, { error: 'incident.validation.titleTooLong' });

/**
 * No se aplica `.trim()` al output: el VO almacena la cadena cruda (espacios y
 * saltos de línea son parte del Markdown). Solo se rechaza «todo espacios» con
 * el mismo mensaje que vacío, y el techo 10.000 sobre la longitud cruda.
 */
export const incidentDescriptionField = z
  .string()
  .min(1, { error: 'incident.validation.descriptionRequired' })
  .max(INCIDENT_DESCRIPTION_MAX_LENGTH, { error: 'incident.validation.descriptionTooLong' })
  .refine((value) => value.trim() !== '', {
    error: 'incident.validation.descriptionRequired',
  });

/**
 * Los selectores eligen ids del contrato de 005; el id llega siempre de la
 * lista del tenant (nunca tecleado), así que la regla de forma es «obligatorio
 * seleccionar». El backend arbitra vigencia real (422 `InvalidCategory`/
 * `InvalidPriority` si dejó de estar activa entre la carga y el envío).
 */
export const createIncidentSchema = z.object({
  title: incidentTitleField,
  description: incidentDescriptionField,
  categoryId: z.string().min(1, { error: 'incident.validation.categoryRequired' }),
  priorityId: z.string().min(1, { error: 'incident.validation.priorityRequired' }),
});

export type CreateIncidentValues = z.infer<typeof createIncidentSchema>;

/** Campos del formulario en orden de foco (patrón `InviteForm`/taxonomy). */
export const INCIDENT_FORM_FIELDS = [
  'title',
  'description',
  'categoryId',
  'priorityId',
] as const;

/**
 * Valores conocidos de `status` en el contrato vivo. Los RESPONSES viajan con
 * el literal del VO (`Open`/`InProgress`/`Resolved`/`Closed` — fixture canónico
 * de T4c: `IncidentResponse.status @example "Open"`, `IncidentStateResponse
 * @example "InProgress"`); la spec ilustrativa y el campo `to` de la petición
 * usan kebab (`open|in-progress|resolved|closed`). La UI NORMALIZA ambas formas
 * (case/separator-insensible) antes de derivar la clave i18n y cae a
 * `incident.status.unknown` para valores fuera de la máquina — fail-closed, la
 * autoridad de qué estados existen es del backend.
 */
export const INCIDENT_STATUSES = ['Open', 'InProgress', 'Resolved', 'Closed'] as const;
export type IncidentStatusValue = (typeof INCIDENT_STATUSES)[number];

/** Alias canónicos → valor del VO. Cubre Pascal, minúsculas y kebab. */
const STATUS_ALIASES: ReadonlyMap<string, IncidentStatusValue> = new Map([
  ['open', 'Open'],
  ['inprogress', 'InProgress'],
  ['resolved', 'Resolved'],
  ['closed', 'Closed'],
]);

/**
 * Normaliza cualquier serialización del contrato (`Open`, `open`, `in-progress`,
 * `InProgress`…) al literal del VO, o `null` si no es un estado conocido. El
 * patrón de separadores es el mismo de `incidentFormFieldForServerError`:
 * minúsculas sin no-letters — sin normalizaciones creativas.
 */
export function normalizeIncidentStatus(status: string | undefined): IncidentStatusValue | null {
  const key = (status ?? '').trim().toLowerCase().replace(/[^a-z]/gu, '');
  return STATUS_ALIASES.get(key) ?? null;
}

/** Clave i18n de etiqueta para cualquier valor de `status` del contrato. */
export function incidentStatusLabelKey(status: string | undefined): string {
  const normalized = normalizeIncidentStatus(status);
  return normalized !== null ? `incident.status.${normalized}` : 'incident.status.unknown';
}

/**
 * `CommentBody` VO (spec 007 §3): 1..5.000 tras trim. Espejo local de forma —
 * el backend revalida (400 `ValidationFailed`) y la marca interna la arbitra el
 * permiso (403 `InternalCommentForbidden`, D9). D8: comentar en `Closed` → 409;
 * la UI oculta el formulario en ese estado (presentación, no autorización).
 */
export const INCIDENT_COMMENT_MAX_LENGTH = 5_000;

export const addIncidentCommentSchema = z.object({
  body: z
    .string()
    .trim()
    .min(1, { error: 'incident.validation.bodyRequired' })
    .max(INCIDENT_COMMENT_MAX_LENGTH, { error: 'incident.validation.bodyTooLong' }),
  isInternal: z.boolean(),
});

export type AddIncidentCommentValues = z.infer<typeof addIncidentCommentSchema>;

/** Campos del formulario de comentario en orden de foco (patrón RHF del feature). */
export const INCIDENT_COMMENT_FIELDS = ['body'] as const;

/**
 * Estado de navegación post-creación: el formulario navega al detalle con
 * `state = { incidentCreated: true }` y la página de detalle muestra el aviso
 * de éxito una sola vez (región `role="status"` no bloqueante, desechable a
 * mano; refrescos del detalle no lo repiten porque el state desaparece).
 */
export const INCIDENT_CREATED_STATE_KEY = 'incidentCreated' as const;

export interface IncidentCreatedNavigationState {
  readonly [INCIDENT_CREATED_STATE_KEY]: true;
}

export function isIncidentCreatedState(state: unknown): boolean {
  return (
    typeof state === 'object' &&
    state !== null &&
    (state as Partial<Record<typeof INCIDENT_CREATED_STATE_KEY, unknown>>)[
      INCIDENT_CREATED_STATE_KEY
    ] === true
  );
}

/**
 * Normaliza una clave de `ProblemDetails.errors` (p. ej. `Title`, `CategoryId`,
 * `category-id`) al nombre de campo del formulario; `undefined` si no coincide.
 * El backend 400 escribe los nombres de propiedad del contrato; la búsqueda
 * es insensible a mayúsculas y separadores para no depender del casing exacto.
 */
export function incidentFormFieldForServerError(
  serverField: string,
): (typeof INCIDENT_FORM_FIELDS)[number] | undefined {
  const normalized = serverField.toLowerCase().replace(/[^a-z]/gu, '');
  return INCIDENT_FORM_FIELDS.find((field) => field.toLowerCase() === normalized);
}

/**
 * Fecha corta (día/mes/año localizados) para la lista. `null` si el valor no es
 * fecha válida (contrato defensivo: la UI nunca pinta crudo técnico). Duplicado
 * deliberado de `formatTaxonomyDate` (features = bounded contexts, AGENTS §2).
 */
export function formatIncidentDate(value: string | null | undefined, language: string): string | null {
  if (value === undefined || value === null || value === '') {
    return null;
  }
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) {
    return null;
  }
  return new Intl.DateTimeFormat(language, { dateStyle: 'medium' }).format(date);
}

/** Fecha + hora (detalle, el instante exacto importa para SLA de 007). */
export function formatIncidentDateTime(
  value: string | null | undefined,
  language: string,
): string | null {
  if (value === undefined || value === null || value === '') {
    return null;
  }
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) {
    return null;
  }
  return new Intl.DateTimeFormat(language, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}
