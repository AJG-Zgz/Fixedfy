import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { usersApi } from '../features/users/api/users-api';
import type { UserListItem } from '../features/users/api/users-api';
import { UsersPage } from '../features/users/pages/UsersPage';

/**
 * Página `/users` (spec 003 T7): tabla paginada con `X-Total-Count` (techo de
 * 100, F-06), invitación (zod local + errores server 400/409/403) y acciones
 * activar/desactivar/rol con manejo explícito de 409/422/404. Se mockea la capa
 * `users-api` (fetch inyectable del hook real de React Query) para no tocar red.
 */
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

const listMock = vi.mocked(usersApi.listUsers);
const inviteMock = vi.mocked(usersApi.inviteUser);
const manageMock = vi.mocked(usersApi.manageUser);

const ACTIVE_USER: UserListItem = {
  id: 'aaaaaaaa-0000-0000-0000-000000000001',
  email: 'admin@acme.test',
  role: 'TenantAdmin',
  status: 'active',
  'created-at': '2026-11-02T09:00:00Z',
  'activated-at': '2026-11-02T09:00:00Z',
};

const INVITED_USER: UserListItem = {
  id: 'bbbbbbbb-0000-0000-0000-000000000002',
  email: 'leo@acme.test',
  role: 'Agent',
  status: 'invited',
  'created-at': '2026-12-01T09:00:00Z',
  'activated-at': null,
};

function renderUsersPage(): void {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/users']}>
        <Routes>
          <Route path="/users" element={<UsersPage />} />
          <Route path="/login" element={<div data-testid="login-route" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

function row(id: string): HTMLElement {
  return screen.getByTestId(`user-row-${id}`);
}

function fillInvite(email: string, role: string, password: string): void {
  fireEvent.change(screen.getByLabelText('Correo electrónico'), { target: { value: email } });
  fireEvent.change(screen.getByLabelText('Rol'), { target: { value: role } });
  fireEvent.change(screen.getByLabelText('Contraseña inicial'), { target: { value: password } });
}

beforeEach(() => {
  listMock.mockReset();
  inviteMock.mockReset();
  manageMock.mockReset();
  listMock.mockResolvedValue({ items: [], totalCount: 0 });
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    passwordChangeRequired: false,
  });
});

describe('UsersPage — tabla paginada (T7)', () => {
  it('renderiza filas, etiquetas de rol/estado y el total de X-Total-Count', async () => {
    listMock.mockResolvedValue({ items: [ACTIVE_USER, INVITED_USER], totalCount: 45 });
    renderUsersPage();

    expect(await screen.findByText('admin@acme.test')).toBeInTheDocument();
    expect(screen.getByText('leo@acme.test')).toBeInTheDocument();
    // `selector: 'td'`: el texto también existe como <option> del select de rol.
    expect(within(row(ACTIVE_USER.id)).getByText('Administrador', { selector: 'td' })).toBeInTheDocument();
    expect(within(row(INVITED_USER.id)).getByText('Agente', { selector: 'td' })).toBeInTheDocument();
    expect(within(row(INVITED_USER.id)).getByText('Invitado')).toBeInTheDocument();
    // 45 usuarios / pageSize 20 ⇒ 3 páginas; el total sale de X-Total-Count.
    expect(screen.getByText('Página 1 de 3 · 45 usuario(s) en total')).toBeInTheDocument();
    expect(listMock).toHaveBeenCalledWith({ page: 1, pageSize: 20 });
  });

  it('navega entre páginas pasando page al backend', async () => {
    listMock.mockResolvedValue({ items: [ACTIVE_USER], totalCount: 45 });
    renderUsersPage();

    await screen.findByText('admin@acme.test');
    fireEvent.click(screen.getByRole('button', { name: 'Página siguiente' }));
    await waitFor(() => {
      expect(listMock).toHaveBeenLastCalledWith({ page: 2, pageSize: 20 });
    });
    expect(screen.getByText('Página 2 de 3 · 45 usuario(s) en total')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Página anterior' }));
    await waitFor(() => {
      expect(listMock).toHaveBeenLastCalledWith({ page: 1, pageSize: 20 });
    });
  });

  it('ofrece tamaños de página hasta el techo 100 (F-06) y page resetea a 1', async () => {
    listMock.mockResolvedValue({ items: [ACTIVE_USER], totalCount: 45 });
    renderUsersPage();

    await screen.findByText('admin@acme.test');
    const select = screen.getByLabelText('Tamaño de página');
    const options = within(select).getAllByRole('option').map((option) => option.textContent);
    expect(options).toEqual(['10', '20', '50', '100']);

    fireEvent.change(select, { target: { value: '100' } });
    await waitFor(() => {
      expect(listMock).toHaveBeenLastCalledWith({ page: 1, pageSize: 100 });
    });
  });

  it('muestra el estado vacío del directorio', async () => {
    listMock.mockResolvedValue({ items: [], totalCount: 0 });
    renderUsersPage();

    expect(await screen.findByText('Todavía no hay usuarios en tu organización.')).toBeInTheDocument();
  });

  it('un 403 Forbidden del backend muestra el panel sin permiso y permite reintentar', async () => {
    listMock.mockRejectedValue(new AuthApiError({ code: 'Forbidden', status: 403 }));
    renderUsersPage();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      'No tienes permiso para ver los usuarios de la organización.',
    );

    fireEvent.click(within(alert).getByRole('button', { name: 'Reintentar' }));
    await waitFor(() => {
      expect(listMock).toHaveBeenCalledTimes(2);
    });
  });

  it('sesión anónima redirige a /login (la página no filtra datos por render)', async () => {
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      passwordChangeRequired: false,
    });
    renderUsersPage();

    expect(await screen.findByTestId('login-route')).toBeInTheDocument();
    expect(listMock).not.toHaveBeenCalled();
  });
});

describe('UsersPage — invitación (T7)', () => {
  it('invita un usuario (feliz) muestra el éxito y refresca la lista', async () => {
    inviteMock.mockResolvedValue({
      id: 'cccccccc-0000-0000-0000-000000000003',
      email: 'leo@acme.test',
      role: 'Agent',
      status: 'invited',
      'password-change-required': true,
    });
    renderUsersPage();

    await screen.findByText('Todavía no hay usuarios en tu organización.');
    fillInvite('leo@acme.test', 'Agent', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Invitar usuario' }));

    await waitFor(() => {
      expect(inviteMock).toHaveBeenCalledWith({
        email: 'leo@acme.test',
        role: 'Agent',
        initialPassword: 'S3gura!2026',
      });
    });
    expect(await screen.findByRole('status')).toHaveTextContent(
      'Usuario invitado correctamente.',
    );
    // La invalidación de ['users'] vuelve a consultar el directorio.
    await waitFor(() => {
      expect(listMock.mock.calls.length).toBeGreaterThanOrEqual(2);
    });
  });

  it('un 409 EmailNotAvailable se muestra traducido (genérico, F-01)', async () => {
    inviteMock.mockRejectedValue(new AuthApiError({ code: 'EmailNotAvailable', status: 409 }));
    renderUsersPage();

    await screen.findByText('Todavía no hay usuarios en tu organización.');
    fillInvite('ocupado@acme.test', 'Agent', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Invitar usuario' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Ese correo electrónico no está disponible.',
    );
  });

  it('un 400 WeakPassword del server se muestra traducido', async () => {
    inviteMock.mockRejectedValue(new AuthApiError({ code: 'WeakPassword', status: 400 }));
    renderUsersPage();

    await screen.findByText('Todavía no hay usuarios en tu organización.');
    fillInvite('nuevo@acme.test', 'Reporter', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Invitar usuario' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'La contraseña inicial no cumple la política de seguridad.',
    );
  });

  it('la política local (zod) bloquea una contraseña débil sin llamar al backend', async () => {
    renderUsersPage();

    await screen.findByText('Todavía no hay usuarios en tu organización.');
    fillInvite('leo@acme.test', 'Agent', 'abc');
    fireEvent.click(screen.getByRole('button', { name: 'Invitar usuario' }));

    expect(
      await screen.findByText('La contraseña debe tener al menos 8 caracteres.'),
    ).toBeInTheDocument();
    expect(inviteMock).not.toHaveBeenCalled();
  });

  it('un email inválido bloquea el envío con mensaje traducido sin llamar al backend', async () => {
    renderUsersPage();

    await screen.findByText('Todavía no hay usuarios en tu organización.');
    fillInvite('no-es-un-email', 'Agent', 'abc');
    fireEvent.click(screen.getByRole('button', { name: 'Invitar usuario' }));

    expect(await screen.findByText('Introduce un correo electrónico válido.')).toBeInTheDocument();
    expect(inviteMock).not.toHaveBeenCalled();
  });
});

describe('UsersPage — acciones activar/desactivar/rol (T7)', () => {
  beforeEach(() => {
    listMock.mockResolvedValue({ items: [ACTIVE_USER, INVITED_USER], totalCount: 2 });
  });

  it('activar un invitado llama al PATCH y confirma', async () => {
    manageMock.mockResolvedValue({
      id: INVITED_USER.id,
      role: 'Agent',
      status: 'active',
      'password-change-required': true,
    });
    renderUsersPage();

    await screen.findByText('leo@acme.test');
    fireEvent.click(within(row(INVITED_USER.id)).getByRole('button', { name: 'Activar' }));

    await waitFor(() => {
      expect(manageMock).toHaveBeenCalledWith(INVITED_USER.id, { status: 'active' });
    });
    expect(await screen.findByRole('status')).toHaveTextContent('Usuario activado.');
  });

  it('desactivar exige confirmación inline (destructiva) y cancelable', async () => {
    manageMock.mockResolvedValue({
      id: ACTIVE_USER.id,
      role: 'TenantAdmin',
      status: 'deactivated',
      'password-change-required': false,
    });
    renderUsersPage();

    await screen.findByText('admin@acme.test');
    fireEvent.click(
      within(row(ACTIVE_USER.id)).getByRole('button', { name: 'Desactivar' }),
    );
    expect(
      within(row(ACTIVE_USER.id)).getByText(/¿Seguro que quieres desactivar/),
    ).toBeInTheDocument();

    fireEvent.click(within(row(ACTIVE_USER.id)).getByRole('button', { name: 'Cancelar' }));
    expect(manageMock).not.toHaveBeenCalled();

    fireEvent.click(within(row(ACTIVE_USER.id)).getByRole('button', { name: 'Desactivar' }));
    fireEvent.click(within(row(ACTIVE_USER.id)).getByRole('button', { name: 'Confirmar' }));

    await waitFor(() => {
      expect(manageMock).toHaveBeenCalledWith(ACTIVE_USER.id, { status: 'deactivated' });
    });
    expect(await screen.findByRole('status')).toHaveTextContent('Usuario desactivado.');
  });

  it('cambiar rol está deshabilitado hasta elegir un rol distinto y aplica el parche', async () => {
    manageMock.mockResolvedValue({
      id: ACTIVE_USER.id,
      role: 'Reporter',
      status: 'active',
      'password-change-required': false,
    });
    renderUsersPage();

    await screen.findByText('admin@acme.test');
    const apply = within(row(ACTIVE_USER.id)).getByRole('button', { name: 'Aplicar rol' });
    expect(apply).toBeDisabled();

    fireEvent.change(within(row(ACTIVE_USER.id)).getByLabelText('Rol'), {
      target: { value: 'Reporter' },
    });
    expect(apply).toBeEnabled();
    fireEvent.click(apply);

    await waitFor(() => {
      expect(manageMock).toHaveBeenCalledWith(ACTIVE_USER.id, { role: 'Reporter' });
    });
    expect(await screen.findByRole('status')).toHaveTextContent('Rol actualizado.');
  });

  it.each([
    ['SelfManagement', 409, 'No puedes gestionar tu propio usuario.'],
    ['LastActiveAdmin', 422, 'No puedes dejar la organización sin un administrador activo.'],
    ['UserNotFound', 404, 'El usuario ya no existe o fue actualizado.'],
  ] as const)(
    'un error %s del PATCH se muestra traducido sin romper la tabla',
    async (code, status, message) => {
      manageMock.mockRejectedValue(new AuthApiError({ code, status }));
      renderUsersPage();

      await screen.findByText('leo@acme.test');
      fireEvent.click(within(row(INVITED_USER.id)).getByRole('button', { name: 'Activar' }));

      expect(await screen.findByRole('alert')).toHaveTextContent(message);
      // La fila sigue visible (el estado local no se optimista-rompe).
      expect(screen.getByText('leo@acme.test')).toBeInTheDocument();
    },
  );
});
