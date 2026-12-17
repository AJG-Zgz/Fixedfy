/**
 * Lógica pura de paginación (spec 006 US-2) y formato de fechas. La lista del
 * backend pagina `?page&pageSize` (defaults 1/20, techo 100) y el total viaja
 * SOLO en la cabecera `X-Total-Count`; si la cabecera falta (proxy que la
 * recorta) se degrada a heurística "página llena ⇒ puede haber siguiente",
 * nunca a un total inventado.
 */
export const MIN_PAGE = 1;
export const DEFAULT_PAGE = 1;
export const DEFAULT_PAGE_SIZE = 20;
export const MAX_PAGE_SIZE = 100;

export function clampPage(page: number): number {
  if (!Number.isFinite(page) || page < MIN_PAGE) {
    return DEFAULT_PAGE;
  }
  return Math.floor(page);
}

export function clampPageSize(pageSize: number): number {
  if (!Number.isFinite(pageSize) || pageSize < MIN_PAGE) {
    return DEFAULT_PAGE_SIZE;
  }
  return Math.min(MAX_PAGE_SIZE, Math.floor(pageSize));
}

/** `X-Total-Count` → número de items del tenant; `null` si no es enter ≥0. */
export function parseTotalCount(headerValue: string | null): number | null {
  if (headerValue === null) {
    return null;
  }
  const trimmed = headerValue.trim();
  if (!/^\d+$/u.test(trimmed)) {
    return null;
  }
  const parsed = Number.parseInt(trimmed, 10);
  return Number.isSafeInteger(parsed) ? parsed : null;
}

/** Páginas totales (`null` sin cabecera). Con 0 incidencias hay 1 página vacía. */
export function incidentTotalPages(totalCount: number | null, pageSize: number): number | null {
  if (totalCount === null || pageSize < 1) {
    return null;
  }
  return Math.max(1, Math.ceil(totalCount / pageSize));
}

export interface NextPageArgs {
  readonly page: number;
  readonly pageSize: number;
  readonly itemCount: number;
  readonly totalCount: number | null;
}

export function hasNextIncidentPage({ page, pageSize, itemCount, totalCount }: NextPageArgs): boolean {
  const pages = incidentTotalPages(totalCount, pageSize);
  if (pages !== null) {
    return page < pages;
  }
  // Sin cabecera `X-Total-Count`: heurística conservadora (página llena).
  return itemCount >= pageSize;
}

/**
 * Fecha UTC del contrato (`created-at`/`updated-at` ISO-8601) como texto
 * estable `AAAA-MM-DD HH:mm UTC`. Se recorta el ISO en vez de `toLocaleString`
 * para ser determinista (Hermes/Node no divergen en tests ni en dispositivo)
 * y no exponer la zona horaria local como si fuera la del servidor.
 */
const ISO_PREFIX = /^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2})/u;

export function formatIncidentDate(isoValue: string | null | undefined): string | null {
  if (typeof isoValue !== 'string' || isoValue === '') {
    return null;
  }
  const match = ISO_PREFIX.exec(isoValue);
  if (match === null) {
    return null;
  }
  return `${match[1] ?? ''} ${match[2] ?? ''} UTC`;
}
