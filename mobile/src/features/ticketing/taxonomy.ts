import type { components } from '@/api-client/schema';

/**
 * Taxonomía del tenant (spec 005) para los selectores de creación (spec 006
 * §7). La API `GET /categories` y `GET /priorities` devuelve TODAS las
 * entradas (incluidas inactivas — sin borrado físico, D2 de 005); el filtrado
 * `is-active` se hace AQUÍ, en cliente, como decisión ratificada de T6: el
 * backend ya rechaza inactivas con 422 uniforme (D6), pero mostrarlas en el
 * selector sería una tentación de error. Funciones puras para testear sin red.
 */
type CategoryResponse = components['schemas']['CategoryResponse'];
type PriorityResponse = components['schemas']['PriorityResponse'];

export interface TaxonomyOption {
  readonly id: string;
  readonly name: string;
}

/** Categorías activas ordenadas por nombre (revalidado en cliente). */
export function activeCategoryOptions(
  categories: readonly CategoryResponse[],
): TaxonomyOption[] {
  const options = categories.flatMap(
    (category): TaxonomyOption[] =>
      category['is-active'] === true &&
      typeof category.id === 'string' &&
      category.id !== '' &&
      typeof category.name === 'string' &&
      category.name !== ''
        ? [{ id: category.id, name: category.name }]
        : [],
  );
  return options.sort((a, b) => a.name.localeCompare(b.name));
}

/**
 * Prioridades activas ordenadas por `sort-order` y empates por nombre
 * (mismo criterio de presentación que el backend de 005; se reordena en
 * cliente por defensividad ante proxies).
 */
export function activePriorityOptions(priorities: readonly PriorityResponse[]): TaxonomyOption[] {
  const options = priorities.flatMap(
    (priority): (TaxonomyOption & { order: number })[] =>
      priority['is-active'] === true &&
      typeof priority.id === 'string' &&
      priority.id !== '' &&
      typeof priority.name === 'string' &&
      priority.name !== '' &&
      typeof priority['sort-order'] === 'number' &&
      Number.isFinite(priority['sort-order'])
        ? [{ id: priority.id, name: priority.name, order: priority['sort-order'] }]
        : [],
  );
  return options
    .sort((a, b) => a.order - b.order || a.name.localeCompare(b.name))
    .map(({ id, name }) => ({ id, name }));
}
