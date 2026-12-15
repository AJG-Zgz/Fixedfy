import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { LoginPage } from '../features/auth/pages/LoginPage';
import { renderAppAt } from './render-app';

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

function renderLoginPage() {
  return render(
    <MemoryRouter initialEntries={['/login']}>
      <Routes>
        <Route path="/login" element={<LoginPage />} />
        <Route path="/login/2fa" element={<div data-testid="challenge">challenge</div>} />
        <Route path="/" element={<div data-testid="home">home</div>} />
      </Routes>
    </MemoryRouter>,
  );
}

function fillForm(email: string, password: string): void {
  fireEvent.change(screen.getByLabelText('Correo electrónico'), { target: { value: email } });
  fireEvent.change(screen.getByLabelText('Contraseña'), { target: { value: password } });
}

/**
 * LoginPage (tarea 5.4): layout accesible con selector de idioma, redirect si
 * ya hay sesión y navegación a `/` tras un login correcto.
 */
describe('LoginPage (tarea 5.4; dos pasos en 004)', () => {
  beforeEach(() => {
    loginMock.mockReset();
    refreshMock.mockReset();
    refreshMock.mockRejectedValue(new AuthApiError({ code: 'MissingRefreshToken', status: 401 }));
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      passwordChangeRequired: false,
      twoFactorRequired: false,
      twoFactorEnabled: false,
      twoFactorChallenge: null,
    });
  });

  it('renderiza el formulario accesible con labels y selector ES/EN', () => {
    renderLoginPage();

    expect(screen.getByRole('heading', { level: 1, name: 'Iniciar sesión' })).toBeInTheDocument();
    expect(screen.getByLabelText('Correo electrónico')).toHaveAttribute('type', 'email');
    expect(screen.getByLabelText('Contraseña')).toHaveAttribute('type', 'password');
    expect(screen.getByRole('button', { name: 'Entrar' })).toBeEnabled();
    expect(screen.getByRole('group')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'ES' })).toHaveAttribute('aria-pressed', 'true');
  });

  it('redirige a / si la sesión ya está autenticada', () => {
    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated' });

    renderLoginPage();

    expect(screen.getByTestId('home')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Iniciar sesión' })).not.toBeInTheDocument();
  });

  it('tras un login correcto navega a /', async () => {
    loginMock.mockResolvedValue({
      kind: 'session',
      tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: false },
    });
    renderLoginPage();

    fillForm('admin@fixedfy.test', 'Admin123!');
    fireEvent.click(screen.getByRole('button', { name: 'Entrar' }));

    await waitFor(() => {
      expect(screen.getByTestId('home')).toBeInTheDocument();
    });
  });

  it('tras un login con two-factor-required navega a /login/2fa (US-2, spec 004)', async () => {
    loginMock.mockResolvedValue({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-1', expiresIn: 300 },
    });
    renderLoginPage();

    fillForm('admin@fixedfy.test', 'Admin123!');
    fireEvent.click(screen.getByRole('button', { name: 'Entrar' }));

    await waitFor(() => {
      expect(screen.getByTestId('challenge')).toBeInTheDocument();
    });
    // Sin sesión todavía: el desafío vive solo en memoria del store.
    expect(useAuthStore.getState().status).toBe('anonymous');
    expect(localStorage.length).toBe(0);
  });

  it('App monta la ruta /login sin romper el shell', async () => {
    renderAppAt('/login');

    expect(screen.getByRole('heading', { level: 1, name: 'Iniciar sesión' })).toBeInTheDocument();
    await waitFor(() => {
      expect(useAuthStore.getState().status).toBe('anonymous');
    });
  });
});
