import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import type { CategoryEntry, PriorityEntry } from '../features/taxonomy/api/taxonomy-api';
import { incidentsApi, type CreateIncidentResult } from '../features/incidents/api/incidents-api';
import { taxonomyApi } from '../features/taxonomy/api/taxonomy-api';
import { CreateIncidentPage } from '../features/incidents/pages/CreateIncidentPage';
import { IncidentDetailPage } from '../features/incidents/pages/IncidentDetailPage';

/**
 * Página `/incidents/new` (spec 006 US-1, T5 web): formulario RHF+zod (título
 * 1..150, descripción 1..10.000, selectores obligatorios), selectores
 * alimentados por la feature 005 mostrando SOLO entradas `is-active` (D6),
 * éxito 201 → invalidación + navegación al DETALLE con aviso (decisión UX T5,
 * ratificable) y errores mapeados a `t()` por código ProblemDetails: 422
 * `InvalidCategory`/`InvalidPriority` (error EN el campo del selector), 403
 * `QuotaExceeded` (banner de cuota), 400 (banner + fieldErrors del server) y
 * red. Se mockean las capas api (patrón del harness de 005) — sin red real.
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

vi.mock('../features/taxonomy/api/taxonomy-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/taxonomy/api/taxonomy-api')>();
  return {
    ...actual,
    taxonomyApi: {
      listCategories: vi.fn(),
      createCategory: vi.fn(),
      updateCategory: vi.fn(),
      listPriorities: vi.fn(),
      createPriority: vi.fn(),
      updatePriority: vi.fn(),
    },
  };
});

const createMock = vi.mocked(incidentsApi.createIncident);
const getMock = vi.mocked(incidentsApi.getIncident);
const listCategoriesMock = vi.mocked(taxonomyApi.listCategories);
const listPrioritiesMock = vi.mocked(taxonomyApi.listPriorities);

/** Una inactiva por tipo: NO debe ofrecerse en los selectores (D6). */
const HARDWARE: CategoryEntry = { id: 'cat-hardware', name: 'Hardware', description: null, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' };
const CUENTAS_INACTIVE: CategoryEntry = { id: 'cat-cuentas', name: 'Cuentas y accesos', description: null, 'is-active': false, 'created-at': '2026-12-16T10:00:00Z' };
const CATEGORIES: CategoryEntry[] = [HARDWARE, CUENTAS_INACTIVE];

const PRIORITIES: PriorityEntry[] = [
  { id: 'pri-critica', name: 'Crítica', 'sort-order': 4, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'pri-alta', name: 'Alta', 'sort-order': 3, 'is-active': false, 'created-at': '2026-12-16T10:00:00Z' },
];

const CREATED: CreateIncidentResult = {
  incidentId: 'aaaaaaaa-0000-0000-0000-000000000001',
  incident: {
    id: 'aaaaaaaa-0000-0000-0000-000000000001',
    reference: 'INC-000001',
    title: 'Impresora atascada',
    description: 'No imprime desde ayer.',
    status: 'Open',
    'category-id': 'cat-hardware',
    'category-name': 'Hardware',
    'priority-id': 'pri-critica',
    'priority-name': 'Crítica',
    'created-by': 'cccccccc-0000-0000-0000-000000000003',
    'created-by-email': 'reporter@fixedfy.test',
    'created-at': '2026-12-16T10:00:00Z',
    'updated-at': null,
  },
};

function renderPage(): void {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/incidents/new']}>
        <Routes>
          <Route path="/incidents/new" element={<CreateIncidentPage />} />
          <Route path="/incidents/:id" element={<IncidentDetailPage />} />
          <Route path="/incidents" element={<div data-testid="list-route" />} />
          <Route path="/login" element={<div data-testid="login-route" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

/** Espera a que las queries de taxonomía 005 resuelvan (selects habilitados). */
async function waitForTaxonomyReady(): Promise<void> {
  await screen.findByRole('option', { name: 'Hardware' });
  await screen.findByRole('option', { name: 'Crítica' });
}

async function fillAndSubmit(title: string, description: string): Promise<void> {
  await waitForTaxonomyReady();
  fireEvent.change(screen.getByLabelText('Título'), { target: { value: title } });
  fireEvent.change(screen.getByLabelText('Descripción'), { target: { value: description } });
  fireEvent.change(screen.getByLabelText('Categoría'), { target: { value: 'cat-hardware' } });
  fireEvent.change(screen.getByLabelText('Prioridad'), { target: { value: 'pri-critica' } });
  fireEvent.click(screen.getByRole('button', { name: 'Crear incidencia' }));
}

beforeEach(() => {
  createMock.mockReset();
  getMock.mockReset();
  listCategoriesMock.mockReset();
  listPrioritiesMock.mockReset();
  listCategoriesMock.mockResolvedValue(CATEGORIES);
  listPrioritiesMock.mockResolvedValue(PRIORITIES);
  createMock.mockResolvedValue(CREATED);
  getMock.mockResolvedValue(CREATED.incident);
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-inc-create',
    passwordChangeRequired: false,
    twoFactorRequired: false,
  });
});

describe('CreateIncidentPage — selectores de taxonomía (D6, feature 005)', () => {
  it('ofrece SOLO las entradas activas y reutiliza las queries de 005', async () => {
    renderPage();
    await waitForTaxonomyReady();

    const categorySelect = screen.getByLabelText('Categoría');
    const prioritySelect = screen.getByLabelText('Prioridad');
    expect(within(categorySelect).getByRole('option', { name: 'Hardware' })).toBeInTheDocument();
    expect(within(categorySelect).queryByRole('option', { name: 'Cuentas y accesos' })).not.toBeInTheDocument();
    expect(within(prioritySelect).getByRole('option', { name: 'Crítica' })).toBeInTheDocument();
    expect(within(prioritySelect).queryByRole('option', { name: 'Alta' })).not.toBeInTheDocument();
    // Una consulta por recurso (keys ['categories'|'priorities', sessionId]).
    expect(listCategoriesMock).toHaveBeenCalledTimes(1);
    expect(listPrioritiesMock).toHaveBeenCalledTimes(1);
  });

  it('sin categorías activas avisa en lugar de dejar el selector mudo', async () => {
    listCategoriesMock.mockResolvedValue([CUENTAS_INACTIVE]);
    renderPage();
    expect(await screen.findByText('No hay categorías activas. Pide al administrador que active alguna.')).toBeInTheDocument();
  });
});

describe('CreateIncidentPage — crear válido (US-1)', () => {
  it('envía el input camel→kebab en la capa api y navega al detalle con aviso', async () => {
    renderPage();
    await fillAndSubmit('  Impresora atascada  ', 'No imprime desde ayer.');

    await waitFor(() => {
      expect(createMock).toHaveBeenCalledWith({
        title: 'Impresora atascada',
        description: 'No imprime desde ayer.',
        categoryId: 'cat-hardware',
        priorityId: 'pri-critica',
      });
    });
    // UX ratificada: destino = DETALLE (`/incidents/{id}`) con el toast de éxito.
    const detail = await screen.findByTestId('incident-detail');
    expect(detail).toBeInTheDocument();
    expect(screen.getByTestId('incident-created-toast')).toHaveTextContent(
      'Incidencia creada correctamente.',
    );
    expect(await within(detail).findByText('INC-000001')).toBeInTheDocument();
  });

  it('si el 201 no resuelve id (contrato defensivo), el aviso queda en el formulario', async () => {
    createMock.mockResolvedValue({ incidentId: '', incident: CREATED.incident });
    renderPage();
    await fillAndSubmit('Sin id', 'Respuesta sin id.');
    expect(await screen.findByTestId('incident-form-success')).toHaveTextContent(
      'Incidencia creada correctamente.',
    );
    expect(screen.queryByTestId('incident-detail')).not.toBeInTheDocument();
  });
});

describe('CreateIncidentPage — validación zod sin tocar la red', () => {
  it('envío vacío muestra los 4 mensajes traducidos y NO llama a la API', async () => {
    renderPage();
    await waitForTaxonomyReady();

    fireEvent.click(screen.getByRole('button', { name: 'Crear incidencia' }));

    expect(await screen.findByText('Introduce un título.')).toBeInTheDocument();
    expect(screen.getByText('Introduce una descripción.')).toBeInTheDocument();
    expect(screen.getByText('Selecciona una categoría.')).toBeInTheDocument();
    expect(screen.getByText('Selecciona una prioridad.')).toBeInTheDocument();
    expect(createMock).not.toHaveBeenCalled();
  });

  it('título >150 y descripción en blanco bloquean sin llamada', async () => {
    renderPage();
    await waitForTaxonomyReady();
    fireEvent.change(screen.getByLabelText('Título'), { target: { value: 'x'.repeat(151) } });
    fireEvent.change(screen.getByLabelText('Descripción'), { target: { value: '    ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Crear incidencia' }));

    expect(await screen.findByText('El título no puede superar los 150 caracteres.')).toBeInTheDocument();
    expect(screen.getByText('Introduce una descripción.')).toBeInTheDocument();
    expect(createMock).not.toHaveBeenCalled();
  });
});

describe('CreateIncidentPage — errores del server mapeados a t() (spec §5)', () => {
  it('el 422 InvalidCategory marca el CAMPO del selector, no un banner', async () => {
    createMock.mockRejectedValue(new AuthApiError({ code: 'InvalidCategory', status: 422 }));
    renderPage();
    await fillAndSubmit('Impresora atascada', 'No imprime.');

    expect(await screen.findByText('La categoría seleccionada ya no está disponible. Elige otra.')).toBeInTheDocument();
    expect(screen.getByLabelText('Categoría')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByTestId('incident-form-alert')).not.toBeInTheDocument();
  });

  it('el 422 InvalidPriority marca el campo de prioridad', async () => {
    createMock.mockRejectedValue(new AuthApiError({ code: 'InvalidPriority', status: 422 }));
    renderPage();
    await fillAndSubmit('Impresora atascada', 'No imprime.');

    expect(await screen.findByText('La prioridad seleccionada ya no está disponible. Elige otra.')).toBeInTheDocument();
    expect(screen.getByLabelText('Prioridad')).toHaveAttribute('aria-invalid', 'true');
  });

  it('el 403 QuotaExceeded muestra un banner de CUOTA destacado (warning)', async () => {
    createMock.mockRejectedValue(new AuthApiError({ code: 'QuotaExceeded', status: 403 }));
    renderPage();
    await fillAndSubmit('Impresora atascada', 'No imprime.');

    const banner = await screen.findByTestId('incident-form-alert');
    expect(banner).toHaveClass('alert--warning');
    expect(banner).toHaveTextContent(
      'Tu organización ha superado la cuota de incidencias. Contacta con el administrador.',
    );
  });

  it('el 400 ValidationFailed pinta banner + mensajes por campo desde ProblemDetails.errors', async () => {
    createMock.mockRejectedValue(
      new AuthApiError({
        code: 'ValidationFailed',
        status: 400,
        fieldErrors: { Title: ['El título no puede quedar vacío.'] },
      }),
    );
    renderPage();
    await fillAndSubmit('Impresora atascada', 'No imprime.');

    const banner = await screen.findByTestId('incident-form-alert');
    expect(banner).toHaveClass('alert--danger');
    expect(banner).toHaveTextContent('Revisa los datos del formulario e inténtalo de nuevo.');
    // El mensaje localizado del backend se pinta bajo el campo afectado.
    expect(await screen.findByText('El título no puede quedar vacío.')).toBeInTheDocument();
  });

  it('un fallo de red se traduce en el banner (nunca texto técnico)', async () => {
    createMock.mockRejectedValue(new AuthApiError({ code: 'NetworkError', status: 0 }));
    renderPage();
    await fillAndSubmit('Impresora atascada', 'No imprime.');
    expect(await screen.findByTestId('incident-form-alert')).toHaveTextContent(
      'No se pudo conectar con el servidor. Comprueba tu conexión.',
    );
  });
});

describe('CreateIncidentPage — sesión', () => {
  it('sesión anónima redirige a /login', () => {
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
      twoFactorRequired: false,
    });
    renderPage();
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
    expect(createMock).not.toHaveBeenCalled();
  });
});
