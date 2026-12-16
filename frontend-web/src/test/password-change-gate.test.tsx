import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { AuthProvider } from '../features/auth/AuthProvider';
import { PasswordChangeGate } from '../features/auth/PasswordChangeGate';
import { useAuthStore } from '../features/auth/auth-store';
import { notifyPasswordChangeRequired } from '../features/auth/session-events';
import { ChangePasswordPage } from '../features/auth/pages/ChangePasswordPage';
import { HomePage } from '../pages/HomePage';
import { AppLayout } from '../components/AppLayout';

/**
 * Gate transversal de cambio de contraseña (spec 003 US-6/H6, T7). Comprueba la
 * redirección y el BLOQUEO de navegación mientras el flag esté activo, tanto por
 * login/refresh (`passwordChangeRequired` en el store) como por la notificación
 * del middleware (`notifyPasswordChangeRequired`), y el desbloqueo al completar.
 *
 * Se compone un router mínimo (QueryClientProvider + AuthProvider +
 * PasswordChangeGate + shell) en lugar del `App` completo para no traer las rutas
 * de usuarios al flujo del gate. El `QueryClientProvider` es necesario porque
 * `AuthProvider` purga el caché en los eventos de sesión (WB-01/BK-04); aquí no
 * hay queries del negocio, solo se satisface el contexto.
 */
vi.mock('../features/auth/api/auth-api', () => ({
  authApi: {
    login: vi.fn(),
    verifyTwoFactor: vi.fn(),
    refresh: vi.fn(),
    logout: vi.fn(),
    changeOwnPassword: vi.fn(),
  },
}));

const loginMock = vi.mocked(authApi.login);
const refreshMock = vi.mocked(authApi.refresh);
const changeMock = vi.mocked(authApi.changeOwnPassword);

function GateHarness({ entry }: { entry: string }) {
  const [queryClient] = useState(
    () => new QueryClient({ defaultOptions: { queries: { retry: false } } }),
  );
  return (
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[entry]}>
        <AuthProvider>
          <Routes>
            <Route path="/login" element={<div data-testid="login-route" />} />
            <Route path="/change-password" element={<ChangePasswordPage />} />
            <Route element={<PasswordChangeGate />}>
              <Route element={<AppLayout />}>
                <Route path="/" element={<HomePage />} />
                <Route path="/users" element={<div data-testid="users-route" />} />
              </Route>
            </Route>
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>
  );
}

beforeEach(() => {
  loginMock.mockReset();
  refreshMock.mockReset();
  changeMock.mockReset();
  refreshMock.mockRejectedValue(new AuthApiError({ code: 'MissingRefreshToken', status: 401 }));
  useAuthStore.setState({
    accessToken: null,
    status: 'anonymous',
    sessionId: null,
    passwordChangeRequired: false,
    twoFactorRequired: false,
    twoFactorEnabled: false,
    twoFactorChallenge: null,
  });
});

describe('PasswordChangeGate — bloqueo de navegación (T7/H6)', () => {
  it('sesión autenticada con flag activo redirige a /change-password desde cualquier ruta', () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      passwordChangeRequired: true,
    });

    render(<GateHarness entry="/users" />);

    // El gate sustituye la ruta solicitada: la app queda bloqueada.
    expect(screen.queryByTestId('users-route')).not.toBeInTheDocument();
    expect(
      screen.getByRole('heading', { level: 1, name: 'Cambio de contraseña obligatorio' }),
    ).toBeInTheDocument();
  });

  it('la notificación del middleware navega a /change-password y bloquea', async () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      passwordChangeRequired: false,
    });

    render(<GateHarness entry="/" />);
    expect(await screen.findByText('Operativo')).toBeInTheDocument();

    // El middleware detectó un 403 PasswordChangeRequired: marca + notifica.
    act(() => {
      useAuthStore.getState().markPasswordChangeRequired();
      notifyPasswordChangeRequired();
    });

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Cambio de contraseña obligatorio' }),
    ).toBeInTheDocument();
    expect(screen.queryByText('Operativo')).not.toBeInTheDocument();
  });

  it('login con password-change-required deja al usuario en /change-password', async () => {
    // El login se gestiona vía LoginPage; aquí se simula su efecto en el store y
    // se comprueba que el gate atrapa la navegación a `/`.
    loginMock.mockResolvedValue({
      kind: 'session',
      tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: true },
    });

    await useAuthStore.getState().login('invited@acme.test', 'Temporal9$');
    expect(useAuthStore.getState().passwordChangeRequired).toBe(true);

    render(<GateHarness entry="/" />);

    expect(
      screen.getByRole('heading', { level: 1, name: 'Cambio de contraseña obligatorio' }),
    ).toBeInTheDocument();
    expect(screen.queryByText('Operativo')).not.toBeInTheDocument();
  });

  it('completar el cambio libera el gate y restaura el acceso', async () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      passwordChangeRequired: true,
    });
    changeMock.mockResolvedValue(undefined);

    render(<GateHarness entry="/change-password" />);

    fireEvent.change(screen.getByLabelText('Contraseña actual'), {
      target: { value: 'Temporal9$' },
    });
    fireEvent.change(screen.getByLabelText('Contraseña nueva'), {
      target: { value: 'S3gura!2026' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    // 204 → completePasswordChange() → Navigate a `/` → shell accesible.
    expect(await screen.findByText('Operativo')).toBeInTheDocument();
    expect(useAuthStore.getState().passwordChangeRequired).toBe(false);
  });
});
