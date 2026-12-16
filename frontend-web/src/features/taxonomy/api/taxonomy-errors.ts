/**
 * Códigos estables del contrato de taxonomía (spec 005 §5/§7; mapa verificado
 * en `TenancyProblemWriter` + `TicketingTexts` de T4): los ProblemDetails de
 * unicidad (`CategoryDuplicateName`/`PriorityDuplicateName`, 409), límite de
 * dominio (`TaxonomyLimitExceeded`, 422) y no-encontrado uniforme cross-tenant
 * (`CategoryNotFound`/`PriorityNotFound`, 404). `Forbidden` (403 sin
 * `Tenant:Configure`), `NoActiveMembership` y `ValidationFailed` (400) provienen
 * de los gates/pipeline de 003. `NetworkError`/`Unknown` son del cliente: nunca
 * se muestra texto técnico al usuario.
 */
export const TAXONOMY_ERROR_CODES = [
  'Forbidden',
  'CategoryDuplicateName',
  'PriorityDuplicateName',
  'TaxonomyLimitExceeded',
  'CategoryNotFound',
  'PriorityNotFound',
  'ValidationFailed',
  'NoActiveMembership',
  'NetworkError',
  'Unknown',
] as const;

export type TaxonomyErrorCode = (typeof TAXONOMY_ERROR_CODES)[number];

const KNOWN_CODES: ReadonlySet<string> = new Set<string>(TAXONOMY_ERROR_CODES);

/** Clave i18n (raíz `taxonomy.errors.*`) para cualquier código del server. */
export function taxonomyErrorKey(code: string): string {
  return KNOWN_CODES.has(code) ? `taxonomy.errors.${code}` : 'taxonomy.errors.Unknown';
}
