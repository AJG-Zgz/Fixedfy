import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import i18n from '../i18n';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { taxonomyApi } from '../features/taxonomy/api/taxonomy-api';
import type { CategoryEntry, PriorityEntry } from '../features/taxonomy/api/taxonomy-api';
import { usersApi } from '../features/users/api/users-api';
import { TaxonomySettingsPage } from '../features/taxonomy/pages/TaxonomySettingsPage';

/**
 * Pantalla Configuración → Taxonomía (spec 005 §6/§8, tarea T5): render de las
 * listas con los defaults sembrados (US-1), crear válido/inválido (US-3),
 * editar parcial (US-4), desactivar/reactivar con confirmación accesible y
 * errores 409/422/404 mapeados a `t()`; gate de UI por rol (D-T5-1: sonda
 * admin-única vía `GET /users`) y sesión anónima. Se mockean las capas
 * `taxonomy-api` y `users-api` (fetch inyectable de los hooks reales de React
 * Query) para no tocar red — mismo harness que `users-page.test.tsx`.
 */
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

vi.mock('../features/users/api/users-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/users/api/users-api')>();
  return {
    ...actual,
    usersApi: {
      listUsers: vi.fn(),
      inviteUser: vi.fn(),
      manageUser: vi.fn(),
    },
  };
});

const listCategoriesMock = vi.mocked(taxonomyApi.listCategories);
const createCategoryMock = vi.mocked(taxonomyApi.createCategory);
const updateCategoryMock = vi.mocked(taxonomyApi.updateCategory);
const listPrioritiesMock = vi.mocked(taxonomyApi.listPriorities);
const createPriorityMock = vi.mocked(taxonomyApi.createPriority);
const updatePriorityMock = vi.mocked(taxonomyApi.updatePriority);
const listUsersMock = vi.mocked(usersApi.listUsers);

/** Defaults D5 sembrados por el backend (US-1) + una inactiva para la UI. */
const DEFAULT_CATEGORIES: CategoryEntry[] = [
  { id: 'cat-hardware', name: 'Hardware', description: 'Averías físicas de equipos', 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'cat-software', name: 'Software', description: null, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'cat-redes', name: 'Redes y conectividad', description: null, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'cat-cuentas', name: 'Cuentas y accesos', description: null, 'is-active': false, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'cat-otro', name: 'Otro', description: null, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
];

/** Orden NO natural a propósito: la UI debe respetar la entrega del backend. */
const PRIORITIES: PriorityEntry[] = [
  { id: 'pri-critica', name: 'Crítica', 'sort-order': 4, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'pri-baja', name: 'Baja', 'sort-order': 1, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'pri-media', name: 'Media', 'sort-order': 2, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' },
  { id: 'pri-alta', name: 'Alta', 'sort-order': 3, 'is-active': false, 'created-at': '2026-12-16T10:00:00Z' },
];

/** Respuestas de mutación (evitan indexaciones no-null en los `mockResolvedValue`). */
const NEW_CATEGORY: CategoryEntry = { id: 'cat-nueva', name: 'Impresoras', description: null, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' };
const NEW_PRIORITY: PriorityEntry = { id: 'pri-nueva', name: 'Media-alta', 'sort-order': 5, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' };
const HARDWARE_RENAMED: CategoryEntry = { id: 'cat-hardware', name: 'Equipos', description: 'Averías físicas de equipos', 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' };
const HARDWARE_DEACTIVATED: CategoryEntry = { id: 'cat-hardware', name: 'Hardware', description: 'Averías físicas de equipos', 'is-active': false, 'created-at': '2026-12-16T10:00:00Z' };
const CUENTAS_REACTIVATED: CategoryEntry = { id: 'cat-cuentas', name: 'Cuentas y accesos', description: null, 'is-active': true, 'created-at': '2026-12-16T10:00:00Z' };

function renderPage(): void {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/settings/taxonomy']}>
        <Routes>
          <Route path="/settings/taxonomy" element={<TaxonomySettingsPage />} />
          <Route path="/login" element={<div data-testid="login-route" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

function categoryRow(id: string): HTMLElement {
  return screen.getByTestId(`taxonomy-row-${id}`);
}

async function openPrioritiesTab(): Promise<void> {
  fireEvent.click(await screen.findByRole('tab', { name: 'Prioridades' }));
}

beforeEach(() => {
  listCategoriesMock.mockReset();
  createCategoryMock.mockReset();
  updateCategoryMock.mockReset();
  listPrioritiesMock.mockReset();
  createPriorityMock.mockReset();
  updatePriorityMock.mockReset();
  listUsersMock.mockReset();
  listCategoriesMock.mockResolvedValue(DEFAULT_CATEGORIES);
  listPrioritiesMock.mockResolvedValue(PRIORITIES);
  listUsersMock.mockResolvedValue({ items: [], totalCount: 1 });
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    sessionId: 'sess-tax',
    passwordChangeRequired: false,
    twoFactorRequired: false,
  });
});

describe('TaxonomySettingsPage — listas y pestañas (US-1/US-2)', () => {
  it('muestra las categorías sembradas con estado y detalle, sin reordenar', async () => {
    renderPage();

    expect(await screen.findByText('Hardware')).toBeInTheDocument();
    expect(screen.getByText('Software')).toBeInTheDocument();
    // Inactiva visible en la lista del Admin (US-2) con etiqueta propia.
    expect(within(categoryRow('cat-cuentas')).getByText('Inactiva')).toBeInTheDocument();
    expect(within(categoryRow('cat-hardware')).getByText('Activa')).toBeInTheDocument();
    // Orden = entrega del backend (NameKey), no reordenación de cliente. El
    // panel de prioridades sigue montado (oculto), así que se scopea al activo.
    const panel = screen.getByTestId('taxonomy-panel-categories');
    const rendered = [...panel.querySelectorAll('[data-testid^="taxonomy-row-"]')].map(
      (row) => row.getAttribute('data-testid'),
    );
    expect(rendered).toEqual(DEFAULT_CATEGORIES.map((entry) => `taxonomy-row-${entry.id}`));
    // Descripción ausente → texto traducido, no crudo ni vacío.
    expect(within(categoryRow('cat-software')).getByText('Sin descripción')).toBeInTheDocument();
    expect(within(categoryRow('cat-hardware')).getByText('Averías físicas de equipos')).toBeInTheDocument();
  });

  it('las prioridades se listan en el orden entregado con su sort-order', async () => {
    renderPage();
    await openPrioritiesTab();

    await screen.findByText('Crítica');
    const ids = [...screen
      .getByTestId('taxonomy-panel-priorities')
      .querySelectorAll('[data-testid^="taxonomy-row-"]')].map((row) =>
      row.getAttribute('data-testid'),
    );
    expect(ids).toEqual(PRIORITIES.map((entry) => `taxonomy-row-${entry.id}`));
    expect(within(categoryRow('pri-critica')).getByText('4')).toBeInTheDocument();
  });

  it('el tabpanel oculto queda fuera del árbol accesible (aria-selected/controls)', async () => {
    renderPage();

    const categoriesTab = await screen.findByRole('tab', { name: 'Categorías' });
    expect(categoriesTab).toHaveAttribute('aria-selected', 'true');
    expect(categoriesTab).toHaveAttribute('aria-controls', 'taxonomy-panel-categories');
    // Formulario del otro tab: no accesible mientras no esté seleccionado.
    expect(screen.queryByRole('heading', { name: 'Añadir prioridad' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'Prioridades' }));
    expect(await screen.findByRole('heading', { name: 'Añadir prioridad' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Añadir categoría' })).not.toBeInTheDocument();
  });
});

describe('TaxonomySettingsPage — crear (US-3)', () => {
  it('crear categoría válido llama a la API, informa y refresca la lista', async () => {
    createCategoryMock.mockResolvedValue(NEW_CATEGORY);
    renderPage();

    await screen.findByText('Hardware');
    const panel = screen.getByTestId('taxonomy-panel-categories');
    fireEvent.change(within(panel).getByLabelText(/^Descripción/), { target: { value: 'AFMs y tóner' } });
    fireEvent.change(within(panel).getByLabelText(/^Nombre/), { target: { value: 'Impresoras' } });
    fireEvent.click(screen.getByRole('button', { name: 'Crear categoría' }));

    await waitFor(() => {
      expect(createCategoryMock).toHaveBeenCalledWith({
        name: 'Impresoras',
        description: 'AFMs y tóner',
      });
    });
    expect(await screen.findByText('Categoría creada.')).toBeInTheDocument();
    // Invalidación de ['categories', sessionId] → reconsulta.
    await waitFor(() => {
      expect(listCategoriesMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });

  it('nombre vacío bloquea el envío con mensaje zod traducido y sin llamada', async () => {
    renderPage();

    await screen.findByText('Hardware');
    fireEvent.click(screen.getByRole('button', { name: 'Crear categoría' }));

    expect(await screen.findByText('Introduce un nombre.')).toBeInTheDocument();
    expect(createCategoryMock).not.toHaveBeenCalled();
  });

  it('sort-order fuera de 1..100 bloquea la creación de prioridad sin llamada', async () => {
    renderPage();
    await openPrioritiesTab();
    await screen.findByText('Crítica');

    const panel = screen.getByTestId('taxonomy-panel-priorities');
    fireEvent.change(within(panel).getByLabelText(/^Nombre/), { target: { value: 'Urgentísima' } });
    fireEvent.change(within(panel).getByLabelText(/Orden de presentación/), { target: { value: '999' } });
    fireEvent.click(screen.getByRole('button', { name: 'Crear prioridad' }));

    expect(await screen.findByText('El orden debe ser un número entero de 1 a 100.')).toBeInTheDocument();
    expect(createPriorityMock).not.toHaveBeenCalled();
  });

  it('crear prioridad válido: sort-order viaja como número', async () => {
    createPriorityMock.mockResolvedValue(NEW_PRIORITY);
    renderPage();
    await openPrioritiesTab();
    await screen.findByText('Crítica');

    const panel = screen.getByTestId('taxonomy-panel-priorities');
    fireEvent.change(within(panel).getByLabelText(/^Nombre/), { target: { value: 'Media-alta' } });
    fireEvent.change(within(panel).getByLabelText(/Orden de presentación/), { target: { value: '5' } });
    fireEvent.click(screen.getByRole('button', { name: 'Crear prioridad' }));

    await waitFor(() => {
      expect(createPriorityMock).toHaveBeenCalledWith({ name: 'Media-alta', sortOrder: 5 });
    });
    expect(await screen.findByText('Prioridad creada.')).toBeInTheDocument();
  });

  it('el 409 CategoryDuplicateName se muestra traducido en el formulario', async () => {
    createCategoryMock.mockRejectedValue(new AuthApiError({ code: 'CategoryDuplicateName', status: 409 }));
    renderPage();

    await screen.findByText('Hardware');
    fireEvent.change(within(screen.getByTestId('taxonomy-panel-categories')).getByLabelText(/^Nombre/), {
      target: { value: 'software' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Crear categoría' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Ya existe una categoría con ese nombre (sin distinguir mayúsculas).',
    );
  });

  it('el 422 TaxonomyLimitExceeded se muestra traducido (límite 200)', async () => {
    createCategoryMock.mockRejectedValue(new AuthApiError({ code: 'TaxonomyLimitExceeded', status: 422 }));
    renderPage();

    await screen.findByText('Hardware');
    fireEvent.change(within(screen.getByTestId('taxonomy-panel-categories')).getByLabelText(/^Nombre/), {
      target: { value: 'Extra' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Crear categoría' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Has alcanzado el máximo de 200 entradas de este tipo. Desactiva alguna en lugar de crear más.',
    );
  });
});

describe('TaxonomySettingsPage — editar (US-4)', () => {
  it('abrir el modal de edición precarga valores y el PATCH solo envía lo modificado', async () => {
    updateCategoryMock.mockResolvedValue(HARDWARE_RENAMED);
    renderPage();

    await screen.findByText('Hardware');
    fireEvent.click(within(categoryRow('cat-hardware')).getByRole('button', { name: 'Editar' }));

    const dialog = await screen.findByRole('dialog', { name: 'Editar categoría' });
    const nameInput = within(dialog).getByLabelText<HTMLInputElement>(/^Nombre/);
    expect(nameInput.value).toBe('Hardware');
    const save = within(dialog).getByRole('button', { name: 'Guardar cambios' });
    expect(save).toBeDisabled();

    fireEvent.change(nameInput, { target: { value: 'Equipos' } });
    expect(save).toBeEnabled();
    fireEvent.click(save);

    await waitFor(() => {
      expect(updateCategoryMock).toHaveBeenCalledWith('cat-hardware', { name: 'Equipos' });
    });
    expect(await screen.findByRole('status')).toHaveTextContent('Cambios guardados.');
    expect(screen.queryByRole('dialog', { name: 'Editar categoría' })).not.toBeInTheDocument();
  });

  it('el 409 PriorityDuplicateName en el edit se muestra dentro del modal (sigue abierto)', async () => {
    updatePriorityMock.mockRejectedValue(new AuthApiError({ code: 'PriorityDuplicateName', status: 409 }));
    renderPage();
    await openPrioritiesTab();
    await screen.findByText('Crítica');

    fireEvent.click(within(categoryRow('pri-critica')).getByRole('button', { name: 'Editar' }));
    const dialog = await screen.findByRole('dialog', { name: 'Editar prioridad' });
    fireEvent.change(within(dialog).getByLabelText(/^Nombre/), { target: { value: 'Media' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Guardar cambios' }));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(
      'Ya existe una prioridad con ese nombre (sin distinguir mayúsculas).',
    );
    expect(screen.getByRole('dialog', { name: 'Editar prioridad' })).toBeInTheDocument();
  });

  it('el foco del dialog vuelve al disparador al cerrar con Escape (ModalDialog de 004)', async () => {
    renderPage();

    await screen.findByText('Hardware');
    const editButton = within(categoryRow('cat-hardware')).getByRole('button', { name: 'Editar' });
    // jsdom no desplaza el foco al hacer click: se enfoca el disparador a mano
    // para verificar la DEVOLUCIÓN del foco al desmontar (contrato ModalDialog).
    editButton.focus();
    fireEvent.click(editButton);

    const dialog = await screen.findByRole('dialog', { name: 'Editar categoría' });
    expect(dialog).toHaveFocus();

    fireEvent.keyDown(document, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(editButton).toHaveFocus();
  });
});

describe('TaxonomySettingsPage — desactivar/reactivar (US-4, D2)', () => {
  it('desactivar exige confirmación en dialog y envía is-active false', async () => {
    updateCategoryMock.mockResolvedValue(HARDWARE_DEACTIVATED);
    renderPage();

    await screen.findByText('Hardware');
    fireEvent.click(within(categoryRow('cat-hardware')).getByRole('button', { name: 'Desactivar' }));

    const dialog = await screen.findByRole('dialog', { name: 'Desactivar «Hardware»' });
    expect(dialog).toHaveTextContent('Desactivar no borra nada');
    expect(within(dialog).getByRole('button', { name: 'Cancelar' })).toBeInTheDocument();

    fireEvent.click(within(dialog).getByRole('button', { name: 'Desactivar' }));

    await waitFor(() => {
      expect(updateCategoryMock).toHaveBeenCalledWith('cat-hardware', { isActive: false });
    });
    expect(await screen.findByRole('status')).toHaveTextContent('Entrada desactivada.');
    await waitFor(() => {
      expect(listCategoriesMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });

  it('cancelar la confirmación no muta nada', async () => {
    renderPage();

    await screen.findByText('Hardware');
    fireEvent.click(within(categoryRow('cat-hardware')).getByRole('button', { name: 'Desactivar' }));
    const dialog = await screen.findByRole('dialog', { name: 'Desactivar «Hardware»' });

    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancelar' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(updateCategoryMock).not.toHaveBeenCalled();
  });

  it('reactivar una inactiva envía is-active true y confirma', async () => {
    updateCategoryMock.mockResolvedValue(CUENTAS_REACTIVATED);
    renderPage();

    await screen.findByText('Hardware');
    fireEvent.click(within(categoryRow('cat-cuentas')).getByRole('button', { name: 'Reactivar' }));

    const dialog = await screen.findByRole('dialog', { name: 'Reactivar «Cuentas y accesos»' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Reactivar' }));

    await waitFor(() => {
      expect(updateCategoryMock).toHaveBeenCalledWith('cat-cuentas', { isActive: true });
    });
    expect(await screen.findByRole('status')).toHaveTextContent('Entrada reactivada.');
  });

  it('un 404 CategoryNotFound del PATCH se traduce en el banner de feedback', async () => {
    updatePriorityMock.mockRejectedValue(new AuthApiError({ code: 'PriorityNotFound', status: 404 }));
    renderPage();
    await openPrioritiesTab();
    await screen.findByText('Crítica');

    fireEvent.click(within(categoryRow('pri-baja')).getByRole('button', { name: 'Desactivar' }));
    const dialog = await screen.findByRole('dialog', { name: 'Desactivar «Baja»' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Desactivar' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'La prioridad ya no existe o fue actualizada.',
    );
  });
});

describe('TaxonomySettingsPage — gate de UI y sesión (spec §6, D-T5-1)', () => {
  it('no-admin (403 en la sonda User:List) no ve la pantalla de administración', async () => {
    listUsersMock.mockRejectedValue(new AuthApiError({ code: 'Forbidden', status: 403 }));
    renderPage();

    expect(await screen.findByText('Solo los administradores de la organización pueden configurar la taxonomía.')).toBeInTheDocument();
    // Sin lista, sin formularios: la administración no se renderiza (UX gate).
    expect(screen.queryByRole('tab', { name: 'Categorías' })).not.toBeInTheDocument();
    expect(listCategoriesMock).not.toHaveBeenCalled();
    expect(listPrioritiesMock).not.toHaveBeenCalled();
  });

  it('sesión anónima redirige a /login sin consultar nada', () => {
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
      twoFactorRequired: false,
    });
    renderPage();

    expect(screen.getByTestId('login-route')).toBeInTheDocument();
    expect(listUsersMock).not.toHaveBeenCalled();
    expect(listCategoriesMock).not.toHaveBeenCalled();
  });

  it('un fallo de red de la sonda muestra el error traducido con reintento', async () => {
    listUsersMock.mockRejectedValue(new AuthApiError({ code: 'NetworkError', status: 0 }));
    renderPage();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('No se pudo conectar con el servidor. Comprueba tu conexión.');
    fireEvent.click(within(alert).getByRole('button', { name: 'Reintentar' }));
    await waitFor(() => {
      expect(listUsersMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });
});

describe('TaxonomySettingsPage — i18n en la pantalla (spec §7)', () => {
  it('al cambiar a EN toda la superficie visible se traduce', async () => {
    renderPage();
    await screen.findByText('Hardware');

    await i18n.changeLanguage('en');

    expect(await screen.findByRole('heading', { name: 'Organization taxonomy' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Categories' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Create category' })).toBeInTheDocument();
    expect(within(categoryRow('cat-cuentas')).getByText('Inactive')).toBeInTheDocument();

    await i18n.changeLanguage('es');
  });
});
