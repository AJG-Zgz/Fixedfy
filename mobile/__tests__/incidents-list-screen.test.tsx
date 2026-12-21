/**
 * Spec 006 T6 — pantalla de lista (`incidents-list-screen.tsx`) con los hooks
 * de datos mockeados (el patrón de `login-screen.test.tsx` de 004: la pantalla
 * se prueba sin red ni provider) y la ruta `app/(tabs)/tickets.tsx` con el
 * router mockeado (navegación tipada: objeto `{pathname, params}`).
 */
import { fireEvent, render, screen } from '@testing-library/react-native';
import React from 'react';

import { useIncidentsPage } from '@/features/ticketing/ticketing-queries';
import type { IncidentsPage } from '@/features/ticketing/ticketing-api';
import { TicketingApiError } from '@/features/ticketing/ticketing-errors';
import { IncidentsListScreen } from '@/screens/incidents-list-screen';
import TicketsTab from '../app/(tabs)/tickets';
import { i18n } from '@/i18n';

jest.mock('@/features/ticketing/ticketing-queries', () => ({
  useIncidentsPage: jest.fn(),
}));

const mockRouter = { push: jest.fn(), replace: jest.fn(), back: jest.fn() };
jest.mock('expo-router', () => ({
  useRouter: () => mockRouter,
}));

jest.setTimeout(30000);

const pageMock = useIncidentsPage as jest.MockedFunction<typeof useIncidentsPage>;

function successState(data: IncidentsPage) {
  return {
    status: 'success' as const,
    data,
    error: null,
    refreshing: false,
    refetch: jest.fn(),
  };
}

const ITEM_1 = {
  id: 'inc-uuid-1',
  reference: 'INC-000001',
  title: 'Impresora atascada',
  status: 'Open',
  'category-name': 'Hardware',
  'priority-name': 'Media',
  'created-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:00:00Z',
};

const ITEM_2 = {
  id: 'inc-uuid-2',
  reference: 'INC-000002',
  title: 'VPN caída',
  status: 'Open',
  'category-name': 'Red',
  'priority-name': 'Alta',
  'created-by-email': 'agent@fixedfy.test',
  'created-at': '2026-12-15T09:30:00Z',
};

describe('IncidentsListScreen (spec 006 US-2/D3)', () => {
  const originalLng = i18n.language;

  beforeEach(async () => {
    jest.clearAllMocks();
    await i18n.changeLanguage('es');
    pageMock.mockReturnValue(
      successState({ items: [ITEM_1, ITEM_2], page: 1, pageSize: 20, totalCount: 41 }),
    );
  });

  afterAll(async () => {
    await i18n.changeLanguage(originalLng);
  });

  it('RenderFilas_camposDelContrato (sin description en la lista)', async () => {
    await render(<IncidentsListScreen />);
    expect(screen.getByTestId('incident-row-inc-uuid-1')).toBeTruthy();
    expect(screen.getByText('INC-000001')).toBeTruthy();
    expect(screen.getByText('Impresora atascada')).toBeTruthy();
    expect(screen.getAllByText('Abierta')).toHaveLength(2); // status 'Open' → t()
    expect(screen.getByText('Hardware')).toBeTruthy();
    expect(screen.getByText('Media')).toBeTruthy();
    expect(screen.getByText('reporter@fixedfy.test')).toBeTruthy();
    expect(screen.getByText('2026-12-16 10:00 UTC')).toBeTruthy();
  });

  it('ResumenConTotal_XTotalCount → «Página 1 de 3 · 41 incidencia(s)»', async () => {
    await render(<IncidentsListScreen />);
    expect(screen.getByText('Página 1 de 3 · 41 incidencia(s) en total')).toBeTruthy();
    expect(screen.getByTestId('incidents-page-prev').props.accessibilityState).toEqual({
      disabled: true,
    });
    expect(screen.getByTestId('incidents-page-next').props.accessibilityState).toEqual({
      disabled: false,
    });
  });

  it('PaginarSiguiente → hook con page=2', async () => {
    pageMock.mockImplementation((page: number, pageSize: number) =>
      successState({
        items: page === 2 ? [ITEM_2] : [ITEM_1],
        page,
        pageSize,
        totalCount: 41,
      }),
    );
    await render(<IncidentsListScreen />);
    await fireEvent.press(screen.getByTestId('incidents-page-next'));
    expect(pageMock).toHaveBeenLastCalledWith(2, 20);
    expect(await screen.findByText('VPN caída')).toBeTruthy();
  });

  it('SinCabeceraTotal → resumen recortado + heurística página llena', async () => {
    const items = Array.from({ length: 20 }, (_, index) => ({
      ...ITEM_1,
      id: `inc-${String(index)}`,
      reference: `INC-${String(index)}`,
    }));
    pageMock.mockReturnValue(
      successState({ items, page: 1, pageSize: 20, totalCount: null }),
    );
    await render(<IncidentsListScreen />);
    expect(screen.getByText('Página 1')).toBeTruthy();
    // Heurística: 20 items = página llena ⇒ puede haber siguiente.
    expect(screen.getByTestId('incidents-page-next').props.accessibilityState).toEqual({
      disabled: false,
    });
  });

  it('Vacío_boardCompartido', async () => {
    pageMock.mockReturnValue(
      successState({ items: [], page: 1, pageSize: 20, totalCount: 0 }),
    );
    await render(<IncidentsListScreen />);
    expect(screen.getByText('Todavía no hay incidencias en tu organización.')).toBeTruthy();
    expect(screen.getByTestId('incidents-page-next').props.accessibilityState).toEqual({
      disabled: true,
    });
  });

  it('ErrorTraducido + Retry → refetch del hook', async () => {
    pageMock.mockReturnValue({
      status: 'error',
      data: null,
      error: new TicketingApiError({ code: 'Forbidden', status: 403 }),
      refreshing: false,
      refetch: jest.fn(),
    });
    await render(<IncidentsListScreen />);
    expect(
      screen.getByText('No tienes permiso para ver o crear incidencias.'),
    ).toBeTruthy();
    await fireEvent.press(screen.getByTestId('incidents-retry'));
    expect(pageMock.mock.results[0]?.value.refetch).toHaveBeenCalledTimes(1);
  });

  it('FilaPress → onOpenIncident(id); fila sin id no navega', async () => {
    const onOpenIncident = jest.fn();
    pageMock.mockReturnValue(
      successState({
        items: [ITEM_1, { reference: 'INC-SIN-ID', title: 'rota' }],
        page: 1,
        pageSize: 20,
        totalCount: 2,
      }),
    );
    await render(<IncidentsListScreen onOpenIncident={onOpenIncident} />);
    await fireEvent.press(screen.getByTestId('incident-row-inc-uuid-1'));
    expect(onOpenIncident).toHaveBeenCalledWith('inc-uuid-1');
    await fireEvent.press(screen.getByTestId('incident-row-1'));
    expect(onOpenIncident).toHaveBeenCalledTimes(1);
  });

  it('BotónNuevo → onCreateNew', async () => {
    const onCreateNew = jest.fn();
    await render(<IncidentsListScreen onCreateNew={onCreateNew} />);
    await fireEvent.press(screen.getByTestId('incidents-new-button'));
    expect(onCreateNew).toHaveBeenCalledTimes(1);
  });

  it('EstadoInProgress_007 → «En curso» (chip extendido, no crudo)', async () => {
    pageMock.mockReturnValue(
      successState({
        items: [{ ...ITEM_1, status: 'InProgress' }],
        page: 1,
        pageSize: 20,
        totalCount: 1,
      }),
    );
    await render(<IncidentsListScreen />);
    expect(screen.getByText('En curso')).toBeTruthy();
  });

  it('EstadoDesconocido → «Estado desconocido» (hueco del contrato, nunca crudo)', async () => {
    pageMock.mockReturnValue(
      successState({
        items: [{ ...ITEM_1, status: 'Reopened' }],
        page: 1,
        pageSize: 20,
        totalCount: 1,
      }),
    );
    await render(<IncidentsListScreen />);
    expect(screen.getByText('Estado desconocido')).toBeTruthy();
  });

  it('Asignado_en_lista → email; sin asignar ("" de la lista) → «Sin asignar»', async () => {
    pageMock.mockReturnValue(
      successState({
        items: [
          { ...ITEM_1, 'assigned-to': 'agent-1', 'assigned-to-email': 'agent@fixedfy.test' },
          { ...ITEM_2, 'assigned-to': null, 'assigned-to-email': '' },
        ],
        page: 1,
        pageSize: 20,
        totalCount: 2,
      }),
    );
    await render(<IncidentsListScreen />);
    // La lista serializa "" cuando no hay asignado → señal de «Sin asignar».
    expect(screen.getByTestId('incident-row-assignee-0').children.join('')).toBe(
      'agent@fixedfy.test',
    );
    expect(screen.getByTestId('incident-row-assignee-1').children.join('')).toBe('Sin asignar');
  });
});

describe('Ruta /tickets — navegación tipada (T6)', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    pageMock.mockReturnValue(
      successState({ items: [ITEM_1], page: 1, pageSize: 20, totalCount: 1 }),
    );
  });

  it('Fila → push {pathname:/tickets/[id], params:{id}}', async () => {
    await render(<TicketsTab />);
    await fireEvent.press(screen.getByTestId('incident-row-inc-uuid-1'));
    expect(mockRouter.push).toHaveBeenCalledWith({
      pathname: '/tickets/[id]',
      params: { id: 'inc-uuid-1' },
    });
  });

  it('Nuevo → push {pathname:/tickets/new}', async () => {
    await render(<TicketsTab />);
    await fireEvent.press(screen.getByTestId('incidents-new-button'));
    expect(mockRouter.push).toHaveBeenCalledWith({ pathname: '/tickets/new' });
  });
});
