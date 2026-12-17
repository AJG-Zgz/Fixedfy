/**
 * Spec 006 T6 — filtrado/orden de taxonomía en cliente (`taxonomy.ts`, WIP
 * ratificado): la API de 005 devuelve TODAS las entradas (sin borrado físico);
 * los selectores de crear muestran SOLO `is-active`. Funciones puras: sin red.
 */
import type { components } from '@/api-client/schema';
import { activeCategoryOptions, activePriorityOptions } from '@/features/ticketing/taxonomy';

type CategoryResponse = components['schemas']['CategoryResponse'];
type PriorityResponse = components['schemas']['PriorityResponse'];

const CATEGORY_BASE: Omit<CategoryResponse, 'name' | 'is-active'> = {
  id: 'cat-1',
  'created-at': '2026-12-01T10:00:00Z',
};

const PRIORITY_BASE: Omit<PriorityResponse, 'name' | 'is-active' | 'sort-order'> = {
  id: 'pri-1',
  'created-at': '2026-12-01T10:00:00Z',
};

describe('taxonomy: activeCategoryOptions', () => {
  it('MantieneSoloActivas_OrdenaPorNombre', () => {
    const options = activeCategoryOptions([
      { ...CATEGORY_BASE, id: 'c3', name: 'Red', 'is-active': true },
      { ...CATEGORY_BASE, id: 'c1', name: 'Hardware', 'is-active': true },
      { ...CATEGORY_BASE, id: 'c2', name: 'Inactiva', 'is-active': false },
      { ...CATEGORY_BASE, id: 'c4', name: 'Software', 'is-active': true },
    ]);
    expect(options.map((option) => option.name)).toEqual(['Hardware', 'Red', 'Software']);
    expect(options.map((option) => option.id)).toEqual(['c1', 'c3', 'c4']);
  });

  it('DescartaEntradasMalFormadas_IdsOVaciosNulos', () => {
    const options = activeCategoryOptions([
      { ...CATEGORY_BASE, id: '', name: 'SinId', 'is-active': true },
      { ...CATEGORY_BASE, id: 'c-ok', name: '', 'is-active': true },
      { ...CATEGORY_BASE, id: 'c-bueno', name: 'Válida', 'is-active': true },
    ] as CategoryResponse[]);
    expect(options).toEqual([{ id: 'c-bueno', name: 'Válida' }]);
  });

  it('ListaVacia_ResultadoVacio', () => {
    expect(activeCategoryOptions([])).toEqual([]);
  });
});

describe('taxonomy: activePriorityOptions', () => {
  it('OrdenaPorSortOrder_EmpatesPorNombre', () => {
    const options = activePriorityOptions([
      { ...PRIORITY_BASE, id: 'p3', name: 'Baja', 'sort-order': 30, 'is-active': true },
      { ...PRIORITY_BASE, id: 'p1', name: 'Crítica', 'sort-order': 10, 'is-active': true },
      { ...PRIORITY_BASE, id: 'p2', name: 'Alta', 'sort-order': 10, 'is-active': true },
      { ...PRIORITY_BASE, id: 'p4', name: 'Archivada', 'sort-order': 5, 'is-active': false },
    ]);
    // Empate a 10: «Alta» < «Crítica» por nombre; la inactiva no entra aunque
    // tenga el mejor sort-order.
    expect(options.map((option) => option.name)).toEqual(['Alta', 'Crítica', 'Baja']);
  });

  it('DescartaSortOrderInvalido_NoNumerico', () => {
    const options = activePriorityOptions([
      { ...PRIORITY_BASE, id: 'p1', name: 'Rota', 'sort-order': Number.NaN, 'is-active': true },
      { ...PRIORITY_BASE, id: 'p2', name: 'Media', 'sort-order': 20, 'is-active': true },
    ] as unknown as PriorityResponse[]);
    expect(options).toEqual([{ id: 'p2', name: 'Media' }]);
  });

  it('NoExponeSortOrder_EnLaOpcion', () => {
    const [option] = activePriorityOptions([
      { ...PRIORITY_BASE, id: 'p1', name: 'Alta', 'sort-order': 10, 'is-active': true },
    ]);
    expect(Object.keys(option ?? {}).sort()).toEqual(['id', 'name']);
  });
});
