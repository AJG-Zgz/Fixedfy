import { z } from 'zod';

/**
 * Reglas de forma del formulario de creación (spec 006 §7; espejo móvil de
 * `incident-form.ts` de la web T5). Son UX inmediata, NO autoridad: el backend
 * revalida con FluentValidation + Domain (`IncidentTitle` 1..150 trim;
 * `IncidentDescription` 1..10.000 SIN trim — espacios significativos en
 * Markdown) y responde `400 ValidationFailed`. Los mensajes son CLAVES i18n
 * (las traduce la UI con `t()`); cero literales por idioma aquí (AGENTS.md §8).
 */
export const INCIDENT_TITLE_MAX_LENGTH = 150;
export const INCIDENT_DESCRIPTION_MAX_LENGTH = 10_000;

export const incidentTitleField = z
  .string()
  .trim()
  .min(1, { error: 'incident.validation.titleRequired' })
  .max(INCIDENT_TITLE_MAX_LENGTH, { error: 'incident.validation.titleTooLong' });

/**
 * Sin `.trim()` en el output (el VO almacena la cadena cruda). Se rechaza
 * «todo espacios» con el mismo mensaje que vacío y el techo 10.000 sobre la
 * longitud cruda.
 */
export const incidentDescriptionField = z
  .string()
  .min(1, { error: 'incident.validation.descriptionRequired' })
  .max(INCIDENT_DESCRIPTION_MAX_LENGTH, { error: 'incident.validation.descriptionTooLong' })
  .refine((value) => value.trim() !== '', {
    error: 'incident.validation.descriptionRequired',
  });

/**
 * Los selectores eligen ids de la lista del tenant (nunca tecleados): la regla
 * de forma es «obligatorio seleccionar». El backend arbitra la vigencia real
 * (422 `InvalidCategory`/`InvalidPriority` si la entrada dejó de estar activa
 * entre la carga del selector y el envío; D6).
 */
export const createIncidentSchema = z.object({
  title: incidentTitleField,
  description: incidentDescriptionField,
});

export type IncidentFormValues = z.infer<typeof createIncidentSchema>;

/** Inputs de texto del formulario (los selectores viven en estado aparte). */
export const INCIDENT_TEXT_FIELDS = ['title', 'description'] as const;
export type IncidentTextField = (typeof INCIDENT_TEXT_FIELDS)[number];
