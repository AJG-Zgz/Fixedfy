/**
 * Spec 006 T6 — lógica pura de paginación/formato (`pagination.ts`, WIP
 * conservado): defaults 1/20, techo 100, `X-Total-Count` defensivo, heurística
 * sin cabecera y fecha UTC determinista.
 */
import {
  DEFAULT_PAGE,
  DEFAULT_PAGE_SIZE,
  MAX_PAGE_SIZE,
  clampPage,
  clampPageSize,
  formatIncidentDate,
  hasNextIncidentPage,
  incidentTotalPages,
  parseTotalCount,
} from '@/features/ticketing/pagination';

describe('pagination: clamp de límites (US-2)', () => {
  it('respeta los defaults del contrato', () => {
    expect(DEFAULT_PAGE).toBe(1);
    expect(DEFAULT_PAGE_SIZE).toBe(20);
    expect(MAX_PAGE_SIZE).toBe(100);
  });

  it.each([
    [1, 1],
    [3, 3],
    [0, 1], // page=0 → default (el backend daría 400)
    [-4, 1],
    [2.7, 2],
    [Number.NaN, 1],
    [Number.POSITIVE_INFINITY, 1],
  ] as const)('clampPage(%p) → %p', (input, expected) => {
    expect(clampPage(input)).toBe(expected);
  });

  it.each([
    [20, 20],
    [100, 100],
    [500, 100], // techo del contrato
    [0, 20],
    [-1, 20],
    [7.9, 7],
    [Number.NaN, 20],
  ] as const)('clampPageSize(%p) → %p', (input, expected) => {
    expect(clampPageSize(input)).toBe(expected);
  });
});

describe('pagination: X-Total-Count', () => {
  it.each([
    ['3', 3],
    ['0', 0],
    ['  42 ', 42],
    [null, null], // proxy que recorta la cabecera
    ['abc', null],
    ['-1', null],
    ['1.5', null],
    ['', null],
  ] as const)('parseTotalCount(%p) → %p', (input, expected) => {
    expect(parseTotalCount(input)).toBe(expected);
  });

  it('rechaza valores no seguros (>Number.MAX_SAFE_INTEGER)', () => {
    expect(parseTotalCount('99999999999999999999')).toBeNull();
  });

  it.each([
    [41, 20, 3],
    [40, 20, 2],
    [0, 20, 1], // 0 incidencias: 1 página vacía
    [null, 20, null], // sin cabecera: sin total de páginas
  ] as const)('incidentTotalPages(%p, %p) → %p', (total, size, expected) => {
    expect(incidentTotalPages(total, size)).toBe(expected);
  });
});

describe('pagination: ¿hay siguiente página?', () => {
  it('con cabecera usa el total exacto', () => {
    expect(hasNextIncidentPage({ page: 2, pageSize: 20, itemCount: 20, totalCount: 41 })).toBe(true);
    expect(hasNextIncidentPage({ page: 3, pageSize: 20, itemCount: 1, totalCount: 41 })).toBe(false);
  });

  it('sin cabecera degrada a heurística de página llena (nunca inventa total)', () => {
    expect(hasNextIncidentPage({ page: 1, pageSize: 20, itemCount: 20, totalCount: null })).toBe(true);
    expect(hasNextIncidentPage({ page: 1, pageSize: 20, itemCount: 7, totalCount: null })).toBe(false);
  });
});

describe('pagination: formato de fecha UTC determinista', () => {
  it('recorta el ISO a `AAAA-MM-DD HH:mm UTC`', () => {
    expect(formatIncidentDate('2026-12-16T10:00:00.1234567Z')).toBe('2026-12-16 10:00 UTC');
    expect(formatIncidentDate('2026-12-16T10:00:00+00:00')).toBe('2026-12-16 10:00 UTC');
  });

  it.each([undefined, null, '', 'no-es-fecha', '16/12/2026'])(
    'valor %p → null (la UI pinta su fallback i18n)',
    (input) => {
      expect(formatIncidentDate(input)).toBeNull();
    },
  );
});
