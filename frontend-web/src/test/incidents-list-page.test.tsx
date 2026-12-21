import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import i18n from '../i18n';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { incidentsApi, type IncidentListItem } from '../features/incidents/api/incidents-api';
import type { IncidentsPageResult } from '../features/incidents/api/incidents-api';
import { IncidentsListPage } from '../features/incidents/pages/IncidentsListPage';

/**
 * Página `/incidents` (spec 006 US-2, T5 web): render del board compartido con
 * las columnas exactas del contrato (reference, title, status-chip,
 * category-name, priority-name, created-by-email, created-at) en el ORDEN de
 * entrega (DESC por `Reference`, T3b; la UI no reordena), paginación con el
 * total de `X-Total-Count` (defaults 1/20, techo 100), clamp de página fuera de
 * rango, fila → detalle, y errores 403/red mapeados a `t()`. Mismo harness de
 * mocks de api-client que la batería de 005 (`taxonomy-page.test.tsx`).
 */
vi.mock('../features/incidents/api/incidents-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/incidents/api/incidents-api')>();
  return {
    ...actual,
    incidentsApi: {
      listIncidents: vi.fn(),
      createIncident: vi.fn(),
      getIncident: vi.fn(),
    },
  };
});

const listMock = vi.mocked(incidentsApi.listIncidents);

const NEWEST_ID = 'aaaaaaaa-0000-0000-0000-000000000002';
const OLDER_ID = 'aaaaaaaa-0000-0000-0000-000000000001';

const NEWEST: IncidentListItem = {
  id: NEWEST_ID,
  reference: 'INC-000002',
  title: 'WiFi lentum en planta 2',
  status: 'Open',
  'category-name': 'Redes y conectividad',
  'priority-name': 'Alta',
  'created-by-email': 'reporter@fixedfy.test',
  'created-at': '2026-12-16T10:00:00Z',
};

const OLDER: IncidentListItem = {
  id: OLDER_ID,
  reference: 'INC-000001',
  title: 'Impresora atascada en recepción',
  status: 'Open',
  'category-name': 'Hardware',
  'priority-name': 'Crítica',
  'created-by-email': 'agent@fixedfy.test',
  'created-at': '2026-12-15T09:30:00Z',
};

function page(items: readonly IncidentListItem[], totalCount: number, pageValue = 1): IncidentsPageResult {
  return { items, page: pageValue, pageSize: 20, totalCount };
}

function renderPage(): void {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/incidents']}>
        <Routes>
          <Route path="/incidents" element={<IncidentsListPage />} />
          <Route path="/incidents/new" element={<div data-testid="create-route" />} />
          <Route path="/incidents/:id" element={<div data-testid="detail-route" />} />
          <Route path="/login" element={<div data-testid="login-route" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

/** Fecha esperada calculada con el MISMO Intl que la UI (no frágil al ICU). */
function esMediumDate(iso: string): string {
  return new Intl.DateTimeFormat('es', { dateStyle: 'medium' }).format(new Date(iso));
}

beforeEach(() => {
  listMock.mockReset();
  listMock.mockResolvedValue(page([NEWEST, OLDER], 25));
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-inc-list',
    passwordChangeRequired: false,
    twoFactorRequired: false,
  });
});

describe('IncidentsListPage — render del board (US-2, D3)', () => {
  it('pinta las columnas del contrato en el orden entregado, con chip Open', async () => {
    renderPage();

    await screen.findByTestId('incidents-table');
    // Orden = entrega del backend (más nueva primero); la UI NO reordena.
    const rendered = [...screen
      .getAllByRole('row')
      .filter((row) => row.getAttribute('data-testid') !== null)]
      .map((row) => row.getAttribute('data-testid'));
    expect(rendered).toEqual([
      `incident-row-${NEWEST_ID}`,
      `incident-row-${OLDER_ID}`,
    ]);

    const row = screen.getByTestId(`incident-row-${NEWEST_ID}`);
    expect(within(row).getByText('INC-000002')).toBeInTheDocument();
    expect(within(row).getByText('WiFi lentum en planta 2')).toBeInTheDocument();
    // Chip de estado traducido por t() (ES «Abierta»), nunca crudo en la UI.
    expect(within(row).getByText('Abierta')).toBeInTheDocument();
    expect(within(row).getByText('Redes y conectividad')).toBeInTheDocument();
    expect(within(row).getByText('Alta')).toBeInTheDocument();
    expect(within(row).getByText('reporter@fixedfy.test')).toBeInTheDocument();
    expect(within(row).getByText(esMediumDate(NEWEST['created-at'] ?? ''))).toBeInTheDocument();
    // La lista no pide ni pinta descripción (solo en el detalle, US-2).
    expect(within(row).queryByText(/no imprime/)).not.toBeInTheDocument();
  });

  it('campos ausentes del contrato defensivo salen con fallbacks i18n, no crudos', async () => {
    const sparse: IncidentListItem = { id: 'sparse-1', title: 'Sin metadatos' };
    listMock.mockResolvedValue(page([sparse], 1));
    renderPage();

    const row = await screen.findByTestId('incident-row-sparse-1');
    expect(within(row).getByText('Sin referencia')).toBeInTheDocument();
    expect(within(row).getByText('Categoría desconocida')).toBeInTheDocument();
    expect(within(row).getByText('Prioridad desconocida')).toBeInTheDocument();
    expect(within(row).getByText('Reportero desconocido')).toBeInTheDocument();
    expect(within(row).getByText('Fecha desconocida')).toBeInTheDocument();
    // Estado no conocido (p. ej. un valor de 007 aún sin traducir) → etiqueta
    // «Estado desconocido», nunca el literal crudo como autoridad visual.
    expect(within(row).getByText('Estado desconocido')).toBeInTheDocument();
  });

  it('el botón «Nueva incidencia» navega a /incidents/new', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Nueva incidencia' }));
    expect(await screen.findByTestId('create-route')).toBeInTheDocument();
  });

  it('tabla accesible: caption, th scope y enlace en el título (teclado) → detalle', async () => {
    renderPage();
    const table = await screen.findByTestId('incidents-table');
    expect(table).toHaveAccessibleName('Incidencias');
    // 007: columna «Asignado a» añade el octavo header (estructura del contrato).
    expect(within(table).getAllByRole('columnheader').length).toBe(8);

    fireEvent.click(within(table).getByRole('link', { name: OLDER.title ?? '' }));
    expect(await screen.findByTestId('detail-route')).toBeInTheDocument();
  });

  it('clic de fila (fuera del enlace) también navega al detalle', async () => {
    renderPage();
    fireEvent.click(await screen.findByTestId(`incident-row-${NEWEST_ID}`));
    expect(await screen.findByTestId('detail-route')).toBeInTheDocument();
  });
});

describe('IncidentsListPage — paginación (X-Total-Count, defaults 1/20, techo 100)', () => {
  it('resumen con el total de la cabecera y siguiente → GET página 2', async () => {
    listMock.mockImplementation(({ page: p }) =>
      Promise.resolve(
        p === 1 ? page([NEWEST, OLDER], 25) : page([{ ...NEWEST, id: 'p2', reference: 'INC-000020' }], 25, 2),
      ),
    );
    renderPage();

    expect(await screen.findByText('Página 1 de 2 · 25 incidencia(s) en total')).toBeInTheDocument();
    expect(listMock).toHaveBeenCalledWith({ page: 1, pageSize: 20 });

    fireEvent.click(screen.getByRole('button', { name: 'Página siguiente' }));
    await waitFor(() => {
      expect(listMock).toHaveBeenCalledWith({ page: 2, pageSize: 20 });
    });
    expect(await screen.findByText('Página 2 de 2 · 25 incidencia(s) en total')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Página siguiente' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Página anterior' })).toBeEnabled();
  });

  it('cambiar tamaño de página (techo 100) reinicia a la página 1', async () => {
    renderPage();
    await screen.findByTestId('incidents-table');

    fireEvent.change(screen.getByLabelText('Tamaño de página'), { target: { value: '100' } });
    await waitFor(() => {
      expect(listMock).toHaveBeenCalledWith({ page: 1, pageSize: 100 });
    });
    const options = within(screen.getByLabelText('Tamaño de página').parentElement as HTMLElement)
      .getAllByRole('option')
      .map((option) => option.getAttribute('value'));
    expect(options).toEqual(['10', '20', '50', '100']);
  });

  it('si el total baja por debajo de la página actual, se hace clamp a la última válida', async () => {
    const calls: number[] = [];
    listMock.mockImplementation(({ page: p }) => {
      calls.push(p);
      return Promise.resolve(p === 1 ? page([NEWEST, OLDER], 25) : page([NEWEST], 15));
    });
    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Página siguiente' }));
    // La página 2 reporta 15 totales (pageCount 1) → efecto de clamp → se
    // reconsuta la última borde válido (página 1), no se deja la tabla vacía.
    await waitFor(() => {
      expect(calls.length).toBeGreaterThanOrEqual(3);
    });
    expect(calls.slice(0, 3)).toEqual([1, 2, 1]);
    expect(await screen.findByText('Página 1 de 2 · 25 incidencia(s) en total')).toBeInTheDocument();
  });

  it('board vacío muestra el mensaje traducido', async () => {
    listMock.mockResolvedValue(page([], 0));
    renderPage();
    expect(await screen.findByTestId('incidents-empty')).toHaveTextContent(
      'Todavía no hay incidencias en tu organización.',
    );
  });
});

describe('IncidentsListPage — errores (spec §5/§6)', () => {
  it('un 403 Forbidden se traduce y el reintento vuelve a consultar', async () => {
    listMock.mockRejectedValue(new AuthApiError({ code: 'Forbidden', status: 403 }));
    renderPage();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('No tienes permiso para ver o crear incidencias.');
    fireEvent.click(within(alert).getByRole('button', { name: 'Reintentar' }));
    await waitFor(() => {
      expect(listMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });

  it('un fallo de red muestra el mensaje de conexión, no texto técnico', async () => {
    listMock.mockRejectedValue(new AuthApiError({ code: 'NetworkError', status: 0 }));
    renderPage();
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'No se pudo conectar con el servidor. Comprueba tu conexión.',
    );
  });
});

describe('IncidentsListPage — sesión', () => {
  it('sesión anónima redirige a /login sin consultar la lista', () => {
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
      twoFactorRequired: false,
    });
    renderPage();
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
    expect(listMock).not.toHaveBeenCalled();
  });

  it('al cambiar a EN el tablero se traduce', async () => {
    renderPage();
    await screen.findByTestId('incidents-table');
    await i18n.changeLanguage('en');
    expect(await screen.findByText('Shared tenant board: every incident in your organization, newest first.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'New incident' })).toBeInTheDocument();
    await i18n.changeLanguage('es');
  });
});

describe('IncidentsListPage — ciclo de vida en la lista (spec 007 §6)', () => {
  /** Lista 007: `assigned-to` (Guid?) + `assigned-to-email` (`""` = sin asignar). */
  const IN_PROGRESS_TAKEN: IncidentListItem = {
    id: 'lifecycle-1',
    reference: 'INC-000010',
    title: 'VPN caída en teletrabajo',
    status: 'InProgress',
    'category-name': 'Redes y conectividad',
    'priority-name': 'Alta',
    'created-by-email': 'reporter@fixedfy.test',
    'created-at': '2026-12-16T11:00:00Z',
    'assigned-to': 'usr-agent',
    'assigned-to-email': 'agent@fixedfy.test',
  };
  const RESOLVED_UNASSIGNED: IncidentListItem = {
    ...IN_PROGRESS_TAKEN,
    id: 'lifecycle-2',
    reference: 'INC-000011',
    status: 'resolved', // kebab defensivo: la UI normaliza (el fixture canónico emite Pascal)
    'assigned-to': null,
    'assigned-to-email': '',
  };

  it('chip extendido por estado y columna «Asignado a» con email', async () => {
    listMock.mockResolvedValue(page([IN_PROGRESS_TAKEN, RESOLVED_UNASSIGNED], 2));
    renderPage();

    const taken = await screen.findByTestId('incident-row-lifecycle-1');
    expect(within(taken).getByText('En curso')).toBeInTheDocument();
    expect(within(taken).getByTestId('incident-assignee-lifecycle-1')).toHaveTextContent(
      'agent@fixedfy.test',
    );
    // data-status normalizado a minúsculas solo como gancho de estilo.
    expect(within(taken).getByTestId('incident-status-badge')).toHaveAttribute(
      'data-status',
      'inprogress',
    );
  });

  it('KEBAB normalizado: «resuelta»; sin asignar («""») → fallback i18n, nunca crudo', async () => {
    listMock.mockResolvedValue(page([IN_PROGRESS_TAKEN, RESOLVED_UNASSIGNED], 2));
    renderPage();

    const unassigned = await screen.findByTestId('incident-row-lifecycle-2');
    expect(within(unassigned).getByText('Resuelta')).toBeInTheDocument();
    expect(within(unassigned).getByTestId('incident-assignee-lifecycle-2')).toHaveTextContent(
      'Sin asignar',
    );
    expect(within(unassigned).getByTestId('incident-status-badge')).toHaveAttribute(
      'data-status',
      'resolved',
    );
  });
});
