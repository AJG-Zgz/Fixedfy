import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AppLayout } from '../components/AppLayout';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { AuthProvider } from '../features/auth/AuthProvider';
import { PasswordChangeGate } from '../features/auth/PasswordChangeGate';
import { TwoFactorGate } from '../features/auth/TwoFactorGate';
import { ChangePasswordPage } from '../features/auth/pages/ChangePasswordPage';
import { SecuritySettingsPage } from '../features/auth/two-factor/pages/SecuritySettingsPage';
import { useAuthStore } from '../features/auth/auth-store';
import { notifyTwoFactorRequired } from '../features/auth/session-events';
import { HomePage } from '../pages/HomePage';

/**
 * Gate transversal de 2FA (spec 004 US-3, WEB-01): espejo de `PasswordChangeGate`
 * — redirect a `/settings/security` y BLOQUEO del resto de la app mientras el
 * flag persista (detectado por el middleware ante `403 TwoFactorRequired` o por
 * la notificación equivalente del puente de sesión). Extras verificados: el
 * destino del propio gate queda exceptuado (sin bucle de redirect), `/login/2fa`
 * vive fuera del guard y la precedencia UI password > 2FA replica la del backend.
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

vi.mock('../features/auth/two-factor/api/two-factor-api', () => ({
  twoFactorApi: {
    setup: vi.fn(),
    activate: vi.fn(),
    regenerateRecoveryCodes: vi.fn(),
    disable: vi.fn(),
  },
}));

const refreshMock = vi.mocked(authApi.refresh);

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
            <Route path="/login/2fa" element={<div data-testid="challenge-route" />} />
            <Route path="/change-password" element={<ChangePasswordPage />} />
            <Route element={<PasswordChangeGate />}>
              <Route element={<TwoFactorGate />}>
                <Route element={<AppLayout />}>
                  <Route path="/" element={<HomePage />} />
                  <Route path="/users" element={<div data-testid="users-route" />} />
                  <Route path="/settings/security" element={<SecuritySettingsPage />} />
                </Route>
              </Route>
            </Route>
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>
  );
}

beforeEach(() => {
  refreshMock.mockReset();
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

describe('TwoFactorGate — bloqueo de navegación (US-3, WEB-01)', () => {
  it('sesión autenticada con flag activo redirige a /settings/security desde cualquier ruta', () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      twoFactorRequired: true,
      twoFactorEnabled: false,
    });

    render(<GateHarness entry="/users" />);

    expect(screen.queryByTestId('users-route')).not.toBeInTheDocument();
    expect(
      screen.getByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();
    // Aviso de obligación visible mientras persista el gate.
    expect(
      screen.getByText(/Debes activar la verificación en dos pasos/i),
    ).toBeInTheDocument();
  });

  it('el destino del gate no se redirige a sí mismo (sin bucle)', () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      twoFactorRequired: true,
    });

    render(<GateHarness entry="/settings/security" />);

    expect(
      screen.getByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();
  });

  it('la notificación del middleware navega a /settings/security y bloquea', async () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      twoFactorRequired: false,
    });

    render(<GateHarness entry="/users" />);
    expect(screen.getByTestId('users-route')).toBeInTheDocument();

    // El middleware detectó un 403 TwoFactorRequired: marca + notifica.
    act(() => {
      useAuthStore.getState().markTwoFactorRequired();
      notifyTwoFactorRequired();
    });

    expect(
      await screen.findByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();
    expect(screen.queryByTestId('users-route')).not.toBeInTheDocument();
  });

  it('completar la activación libera el gate y restaura el acceso', () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      twoFactorRequired: true,
    });

    render(<GateHarness entry="/" />);
    expect(
      screen.getByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();

    act(() => {
      useAuthStore.getState().completeTwoFactorSetup();
    });

    // El usuario quedó en /settings/security (el redirect ya ocurrió): el flag
    // liberado no lo mueve, pero deja de bloquear cualquier navegación nueva.
    expect(
      screen.getByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();

    // Y una navegación nueva ya no está bloqueada:
    act(() => {
      useAuthStore.setState({ twoFactorRequired: false });
    });
    render(
      <MemoryRouter initialEntries={['/users']}>
        <Routes>
          <Route element={<TwoFactorGate />}>
            <Route path="/users" element={<div data-testid="users-route" />} />
          </Route>
        </Routes>
      </MemoryRouter>,
    );
    expect(screen.getByTestId('users-route')).toBeInTheDocument();
  });

  it('/login/2fa vive fuera del gate: un desafío pendiente no se redirige a seguridad', () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      twoFactorRequired: true,
      twoFactorChallenge: { twoFactorToken: 'chal', expiresIn: 300, expiresAt: Date.now() },
    });

    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <MemoryRouter initialEntries={['/login/2fa']}>
          <AuthProvider>
            <Routes>
              <Route path="/login/2fa" element={<div data-testid="challenge-route" />} />
              <Route element={<TwoFactorGate />}>
                <Route element={<AppLayout />}>
                  <Route path="/settings/security" element={<SecuritySettingsPage />} />
                </Route>
              </Route>
            </Routes>
          </AuthProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(screen.getByTestId('challenge-route')).toBeInTheDocument();
  });

  it('precedencia UI sin deadlock: con ambos flags manda el gate de contraseña', () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      passwordChangeRequired: true,
      twoFactorRequired: true,
    });

    render(<GateHarness entry="/" />);

    expect(
      screen.getByRole('heading', { level: 1, name: 'Cambio de contraseña obligatorio' }),
    ).toBeInTheDocument();
  });
});
