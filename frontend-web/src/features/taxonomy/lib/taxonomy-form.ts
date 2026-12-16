import { z } from 'zod';

/**
 * Fragmentos zod COMPARTIDOS por los formularios de crear/editar de la
 * taxonomía (spec 005 §6). Espejo local de las reglas de forma del VO
 * (`TaxonomyName` 1..100 trim, `TaxonomyDescription` ≤500, `SortOrder` 1..100):
 * UX inmediata, no autoridad — el backend revalida con FluentValidation +
 * Domain y responde `400 ValidationFailed` (mismo patrón que la política de
 * contraseña espejada de 003). Los mensajes son CLAVES i18n (`t()` en la UI).
 */

/** `TaxonomyName`: 1..100 tras trim (la unicidad case-insensitive la arbitra BD). */
export const taxonomyNameField = z
  .string()
  .trim()
  .min(1, { error: 'taxonomy.validation.nameRequired' })
  .max(100, { error: 'taxonomy.validation.nameTooLong' });

/** `TaxonomyDescription`: opcional, ≤500 (cadena vacía = sin descripción). */
export const taxonomyDescriptionField = z
  .string()
  .max(500, { error: 'taxonomy.validation.descriptionTooLong' });

/**
 * `SortOrder`: entero 1..100 (regla de dominio 4). El input NUMÉRICO se registra
 * con `valueAsNumber: true` (RHF), así que zod recibe `number` sin coerce
 * (vac/no numérico → NaN → inválido con mensaje propio).
 */
export const taxonomySortOrderField = z
  .number({ error: 'taxonomy.validation.sortOrderInvalid' })
  .int({ error: 'taxonomy.validation.sortOrderInvalid' })
  .min(1, { error: 'taxonomy.validation.sortOrderInvalid' })
  .max(100, { error: 'taxonomy.validation.sortOrderInvalid' });

export const createCategorySchema = z.object({
  name: taxonomyNameField,
  description: taxonomyDescriptionField,
});

export const createPrioritySchema = z.object({
  name: taxonomyNameField,
  sortOrder: taxonomySortOrderField,
});

/**
 * Estado en los formularios de edición: radiances con valores del CONTRATO UI
 * ('active' | 'inactive') — RHF entrega strings en radios/selects, así que el
 * booleano `is-active` del contrato se traduce en el propio formulario
 * (`patch.isActive = status === 'active'` solo si cambia).
 */
export const taxonomyStatusField = z.enum(['active', 'inactive']);

export type TaxonomyStatusValue = z.infer<typeof taxonomyStatusField>;

export const editCategorySchema = z.object({
  name: taxonomyNameField,
  description: taxonomyDescriptionField,
  status: taxonomyStatusField,
});

export const editPrioritySchema = z.object({
  name: taxonomyNameField,
  sortOrder: taxonomySortOrderField,
  status: taxonomyStatusField,
});

export type CreateCategoryValues = z.infer<typeof createCategorySchema>;
export type CreatePriorityValues = z.infer<typeof createPrioritySchema>;
export type EditCategoryValues = z.infer<typeof editCategorySchema>;
export type EditPriorityValues = z.infer<typeof editPrioritySchema>;

/**
 * Fecha corta del contrato en el idioma activo; `null` si el valor no es fecha
 * válida. Duplicado deliberado de `formatContractDate` (users): las features son
 * bounded contexts independientes (Ticketing vs Identity, AGENTS §2/§13) y un
 * helper de presentación de 12 líneas no justifica un acoplamiento cross-feature.
 */
export function formatTaxonomyDate(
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
  return new Intl.DateTimeFormat(language, { dateStyle: 'medium' }).format(date);
}
