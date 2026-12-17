import type { QueryKey } from './ticketing-cache';

/**
 * Constructores de keys del feature (spec 006 §7 / tarea T6; mismas tuplas que
 * la web T5 en `use-incidents.ts`):
 *
 * - lista:    `['incidents', sessionId, page, pageSize]`
 * - detalle:  `['incident', sessionId, id]`
 * - taxonomía:`['categories', sessionId]` / `['priorities', sessionId]`
 *
 * `pageSize` entra en la key (desviación respecto al literal de spec §7, que
 * solo pedía `page`) por la misma razón ratificada en web: cambiar el tamaño
 * cambia la proyección y no puede compartir entrada de caché. El `sessionId`
 * acota el caché a la sesión vigente (AGENTS.md §15): el tenant lo deriva el
 * backend del JWT, la app jamás lo inventa.
 */

export function incidentsQueryKey(
  sessionId: string,
  page: number,
  pageSize: number,
): QueryKey {
  return ['incidents', sessionId, page, pageSize];
}

export function incidentQueryKey(sessionId: string, id: string): QueryKey {
  return ['incident', sessionId, id];
}

export function categoriesQueryKey(sessionId: string): QueryKey {
  return ['categories', sessionId];
}

export function prioritiesQueryKey(sessionId: string): QueryKey {
  return ['priorities', sessionId];
}

/** Prefijo de lista de la sesión: se invalida entero tras cada alta (D3). */
export function incidentsListPrefixKey(sessionId: string): QueryKey {
  return ['incidents', sessionId];
}
