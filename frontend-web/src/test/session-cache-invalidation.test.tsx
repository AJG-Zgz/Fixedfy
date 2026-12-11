import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AuthProvider } from '../features/auth/AuthProvider';
import { authApi } from '../features/auth/api/auth-api';
import { useAuthStore } from '../features/auth/auth-store';
import { notifySessionExpired } from '../features/auth/session-events';
import { UsersPage } from '../features/users/pages/UsersPage';
import { usersQueryKey } from '../features/users/hooks/use-users';
import { usersApi, type UserListItem } from '../features/users/api/users-api';

/**
 * WB-01 / BK-04 (AUD-01): el caché de React Query del directorio (PII: emails,
 * roles, estados) no debe sobrevivir al cierre de sesión. Se reproduce el flujo
 * de la auditoría: el usuario A carga `/users`, la sesión termina (logout o
 * expiración) y el usuario B entra en la MISMA app (mismo `QueryClient`, como en
 * una SPA real). Antes de que el fetch de B resuelva, la UI de B NO puede contener
 * ningún dato de A (ni por rehidratación de caché ni por `keepPreviousData`).
 *
 * Enfoque exacto del aislamiento temporal:
 *  - La primera página de A se resuelve (tabla con `ana@acme.test`) y se comprueba
 *    que la caché contiene su key de sesión.
 *  - Tras `logout()` / `notifySessionExpired()` se comprueba `getQueryData(key A)`
 *    vacío (purga real del `QueryClient`) y que `AuthProvider` redirige a `/login`.
 *  - Para B se re-monta con el fetch SIN resolver (promesa diferida): así la
 *    aserción "A no aparece antes de que el fetch de B resuelva" es exacta, porque
 *    B aún está `isPending` (tabla en loading) y la key de B es distinta a la de A.
 *    Se resuelve la promesa al final para confirmar que solo entonces aparece B.
 */

vi.mock('../features/auth/api/auth-api', () => ({
  authApi: {
    login: vi.fn(),
    refresh: vi.fn(),
    logout: vi.fn(),
    changeOwnPassword: vi.fn(),
  },
}));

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
const logoutMock = vi.mocked(authApi.logout);
const refreshMock = vi.mocked(authApi.refresh);

const SESSION_A = 'session-aaaa';
const SESSION_B = 'session-bbbb';
const FIRST_PAGE = { page: 1, pageSize: 20 } as const;

const USER_A: UserListItem = {
  id: 'aaaaaaaa-0000-0000-0000-000000000001',
  email: 'ana@acme.test',
  role: 'TenantAdmin',
  status: 'active',
  'created-at': '2026-11-02T09:00:00Z',
  'activated-at': '2026-11-02T09:00:00Z',
};

const USER_B: UserListItem = {
  id: 'bbbbbbbb-0000-0000-0000-000000000002',
  email: 'ben@acme.test',
  role: 'Agent',
  status: 'active',
  'created-at': '2026-11-03T09:00:00Z',
  'activated-at': '2026-11-03T09:00:00Z',
};

/** Un `QueryClient` por test, compartido entre los dos montajes (A y B). */
let queryClient: QueryClient;

function renderHarness(): void {
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/users']}>
        <AuthProvider>
          <Routes>
            <Route path="/users" element={<UsersPage />} />
            <Route path="/login" element={<div data-testid="login-route" />} />
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

/** Monta `/users` con la sesión dada autenticada (evita el refresh de arranque). */
function authenticate(sessionId: string, token: string): void {
  useAuthStore.setState({
    accessToken: token,
    status: 'authenticated',
    sessionId,
    passwordChangeRequired: false,
  });
}

async function loadDirectoryForA(): Promise<void> {
  authenticate(SESSION_A, 'jwt-a');
  listMock.mockResolvedValueOnce({ items: [USER_A], totalCount: 1 });
  renderHarness();
  expect(await screen.findByText('ana@acme.test')).toBeInTheDocument();
}

beforeEach(() => {
  cleanup();
  listMock.mockReset();
  logoutMock.mockReset();
  refreshMock.mockReset();
  logoutMock.mockResolvedValue(undefined);
  // El bootstrap solo dispara refresh si montamos anónimo; aquí siempre autenticamos.
  refreshMock.mockResolvedValue({ accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: false });
  useAuthStore.setState({
    accessToken: null,
    status: 'anonymous',
    sessionId: null,
    passwordChangeRequired: false,
  });
  queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
});

describe('WB-01 — el caché del directorio se purga al cerrar sesión', () => {
  it('logout: tras cerrar sesión y entrar B, el email de A no aparece antes de que el fetch de B resuelva', async () => {
    await loadDirectoryForA();

    // La caché contiene los datos de A bajo su key de sesión.
    expect(
      queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE)),
    ).toBeDefined();

    // Cierre de sesión explícito: store anónimo + notificación de fin de sesión.
    await act(async () => {
      await useAuthStore.getState().logout();
    });

    expect(useAuthStore.getState()).toMatchObject({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
    });
    // WB-01: la purga vacía el QueryClient, no queda rastro de A.
    expect(queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE))).toBeUndefined();
    // AuthProvider redirige a /login (UsersPage ya no está autenticado).
    expect(await screen.findByTestId('login-route')).toBeInTheDocument();

    // Entra B en la MISMA app (mismo QueryClient). Su fetch NO resuelve todavía.
    cleanup();
    listMock.mockClear();
    let resolveB: (value: { items: readonly UserListItem[]; totalCount: number }) => void =
      () => {};
    const pendingB = new Promise<{ items: readonly UserListItem[]; totalCount: number }>(
      (resolve) => {
        resolveB = resolve;
      },
    );
    listMock.mockImplementationOnce(() => pendingB);
    authenticate(SESSION_B, 'jwt-b');
    renderHarness();

    // El fetch de B se dispara (caché previa no satisface la nueva key de sesión).
    await waitFor(() => {
      expect(listMock).toHaveBeenCalledTimes(1);
    });
    // A no está en el DOM ni en caché; B aún `isPending` (tabla en loading).
    expect(screen.queryByText('ana@acme.test')).not.toBeInTheDocument();
    expect(screen.queryByText('ben@acme.test')).not.toBeInTheDocument();
    expect(queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE))).toBeUndefined();
    expect(queryClient.getQueryData(usersQueryKey(SESSION_B, FIRST_PAGE))).toBeUndefined();

    // Al resolver B aparece solo su dato; el de A nunca se rehidrata.
    await act(async () => {
      resolveB({ items: [USER_B], totalCount: 1 });
      await pendingB;
    });
    expect(await screen.findByText('ben@acme.test')).toBeInTheDocument();
    expect(screen.queryByText('ana@acme.test')).not.toBeInTheDocument();
  });

  it('expiración: notifySessionExpired purga la caché de A y B no la rehidrata antes de su fetch', async () => {
    await loadDirectoryForA();

    expect(
      queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE)),
    ).toBeDefined();

    // El middleware notifica expiración (ruta AuthProvider, sin botón de logout).
    act(() => {
      notifySessionExpired();
    });

    expect(useAuthStore.getState()).toMatchObject({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
    });
    expect(queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE))).toBeUndefined();
    expect(await screen.findByTestId('login-route')).toBeInTheDocument();

    cleanup();
    listMock.mockClear();
    let resolveB: (value: { items: readonly UserListItem[]; totalCount: number }) => void =
      () => {};
    const pendingB = new Promise<{ items: readonly UserListItem[]; totalCount: number }>(
      (resolve) => {
        resolveB = resolve;
      },
    );
    listMock.mockImplementationOnce(() => pendingB);
    authenticate(SESSION_B, 'jwt-b');
    renderHarness();

    await waitFor(() => {
      expect(listMock).toHaveBeenCalledTimes(1);
    });
    expect(screen.queryByText('ana@acme.test')).not.toBeInTheDocument();
    expect(queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE))).toBeUndefined();

    await act(async () => {
      resolveB({ items: [USER_B], totalCount: 1 });
      await pendingB;
    });
    expect(await screen.findByText('ben@acme.test')).toBeInTheDocument();
    expect(screen.queryByText('ana@acme.test')).not.toBeInTheDocument();
  });
});

describe('WB-01 — aislamiento adicional por identidad de sesión en las query keys', () => {
  it('la key de B es distinta a la de A: aunque la caché NO se purgue, B no rehidrata A', async () => {
    // A carga y su dato queda en caché (NO hacemos logout/expiración aquí: se
    // valida por separado que la key con sessionId basta para el aislamiento).
    authenticate(SESSION_A, 'jwt-a');
    listMock.mockResolvedValue({ items: [USER_A], totalCount: 1 });
    renderHarness();
    expect(await screen.findByText('ana@acme.test')).toBeInTheDocument();
    expect(queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE))).toBeDefined();

    // Sin purga: montamos B reutilizando el mismo QueryClient (que aún guarda A).
    cleanup();
    let resolveB: (value: { items: readonly UserListItem[]; totalCount: number }) => void =
      () => {};
    const pendingB = new Promise<{ items: readonly UserListItem[]; totalCount: number }>(
      (resolve) => {
        resolveB = resolve;
      },
    );
    listMock.mockImplementationOnce(() => pendingB);
    authenticate(SESSION_B, 'jwt-b');
    renderHarness();

    await waitFor(() => {
      expect(listMock).toHaveBeenCalled();
    });
    // La caché de A sigue viva (no hubo purga), pero B usa otra key y no la lee.
    expect(queryClient.getQueryData(usersQueryKey(SESSION_A, FIRST_PAGE))).toBeDefined();
    expect(screen.queryByText('ana@acme.test')).not.toBeInTheDocument();

    await act(async () => {
      resolveB({ items: [USER_B], totalCount: 1 });
      await pendingB;
    });
    expect(await screen.findByText('ben@acme.test')).toBeInTheDocument();
  });
});
