import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { AuthProvider } from '../features/auth/AuthProvider';
import { useAuthStore } from '../features/auth/auth-store';
import { notifySessionExpired } from '../features/auth/session-events';

vi.mock('../features/auth/api/auth-api', () => ({
  authApi: {
    login: vi.fn(),
    refresh: vi.fn(),
    logout: vi.fn(),
    changeOwnPassword: vi.fn(),
  },
}));

const refreshMock = vi.mocked(authApi.refresh);

/** Cliente exportado para que los tests inspeccionen/validen la purga del caché. */
let queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

function renderProvider() {
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/']}>
        <AuthProvider>
          <Routes>
            <Route path="/" element={<div data-testid="home">home</div>} />
            <Route path="/login" element={<div data-testid="login">login</div>} />
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

/**
 * Bootstrap de sesión (tarea 5.2): refresh silencioso único al arrancar que no
 * rompe la app si falla, y redirect a /login cuando el middleware notifica
 * expiración.
 */
describe('AuthProvider (tarea 5.2)', () => {
  beforeEach(() => {
    refreshMock.mockReset();
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      passwordChangeRequired: false,
    });
  });

  it('un refresh inicial correcto restaura la sesión', async () => {
    refreshMock.mockResolvedValue({
      accessToken: 'jwt',
      expiresIn: 900,
      passwordChangeRequired: false,
    });

    renderProvider();

    await waitFor(() => {
      expect(useAuthStore.getState().status).toBe('authenticated');
    });
    expect(refreshMock).toHaveBeenCalledTimes(1);
    expect(useAuthStore.getState().accessToken).toBe('jwt');
    expect(screen.getByTestId('home')).toBeInTheDocument();
  });

  it('si el refresh inicial falla queda anónimo SIN redirigir ni romper la app', async () => {
    refreshMock.mockRejectedValue(new AuthApiError({ code: 'MissingRefreshToken', status: 401 }));

    renderProvider();

    await waitFor(() => {
      expect(refreshMock).toHaveBeenCalledTimes(1);
    });
    await waitFor(() => {
      expect(useAuthStore.getState().status).toBe('anonymous');
    });
    expect(screen.getByTestId('home')).toBeInTheDocument();
    expect(screen.queryByTestId('login')).not.toBeInTheDocument();
  });

  it('la expiración notificada limpia la sesión y redirige a /login', async () => {
    refreshMock.mockRejectedValue(new AuthApiError({ code: 'MissingRefreshToken', status: 401 }));
    renderProvider();
    await waitFor(() => {
      expect(refreshMock).toHaveBeenCalledTimes(1);
    });

    act(() => {
      notifySessionExpired();
    });

    await waitFor(() => {
      expect(screen.getByTestId('login')).toBeInTheDocument();
    });
    expect(useAuthStore.getState()).toMatchObject({ accessToken: null, status: 'anonymous' });
  });
});
