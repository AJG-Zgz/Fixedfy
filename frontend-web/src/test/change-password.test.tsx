import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { ChangePasswordPage } from '../features/auth/pages/ChangePasswordPage';

/**
 * Flujo de cambio de contraseña OBLIGATORIO (spec 003 US-6, T7): guards de
 * acceso, espejo local de la política (no se llama al server si falla la
 * validación), `204` ⇒ gate liberado + navegación, y errores traducidos
 * (`401 InvalidCredentials`, `429` con `Retry-After` en segundos).
 */
vi.mock('../features/auth/api/auth-api', () => ({
  authApi: {
    login: vi.fn(),
    refresh: vi.fn(),
    logout: vi.fn(),
    changeOwnPassword: vi.fn(),
  },
}));

const changeMock = vi.mocked(authApi.changeOwnPassword);

function renderChangePassword() {
  return render(
    <MemoryRouter initialEntries={['/change-password']}>
      <Routes>
        <Route path="/change-password" element={<ChangePasswordPage />} />
        <Route path="/login" element={<div data-testid="login-route" />} />
        <Route path="/" element={<div data-testid="home-route" />} />
      </Routes>
    </MemoryRouter>,
  );
}

function fill(current: string, next: string): void {
  fireEvent.change(screen.getByLabelText('Contraseña actual'), { target: { value: current } });
  fireEvent.change(screen.getByLabelText('Contraseña nueva'), { target: { value: next } });
}

beforeEach(() => {
  changeMock.mockReset();
  useAuthStore.setState({
    accessToken: 'jwt',
    status: 'authenticated',
    passwordChangeRequired: true,
  });
});

describe('ChangePasswordPage (T7)', () => {
  it('sin sesión redirige a /login', () => {
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      passwordChangeRequired: false,
    });
    renderChangePassword();
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
  });

  it('con sesión sin cambio pendiente redirige a la app', () => {
    useAuthStore.setState({ passwordChangeRequired: false });
    renderChangePassword();
    expect(screen.getByTestId('home-route')).toBeInTheDocument();
  });

  it('muestra el formulario accesible con la pista de la política', () => {
    renderChangePassword();

    expect(
      screen.getByRole('heading', { level: 1, name: 'Cambio de contraseña obligatorio' }),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Contraseña actual')).toHaveAttribute('type', 'password');
    expect(screen.getByLabelText('Contraseña nueva')).toHaveAttribute('type', 'password');
    expect(
      screen.getByText('Mínimo 8 caracteres con mayúscula, minúscula, dígito y símbolo.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Guardar contraseña' })).toBeEnabled();
  });

  it('la política local bloquea una contraseña nueva débil sin llamar al backend', async () => {
    renderChangePassword();

    fill('Temporal9$', 'abc');
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    expect(
      await screen.findByText('La contraseña debe tener al menos 8 caracteres.'),
    ).toBeInTheDocument();
    expect(changeMock).not.toHaveBeenCalled();
    // El gate sigue activo (no se liberó nada).
    expect(useAuthStore.getState().passwordChangeRequired).toBe(true);
  });

  it('exige la contraseña actual', async () => {
    renderChangePassword();

    fill('', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    expect(await screen.findByText('Introduce tu contraseña actual.')).toBeInTheDocument();
    expect(changeMock).not.toHaveBeenCalled();
  });

  it('rechaza una nueva sin dígito (política)', async () => {
    renderChangePassword();

    fill('Temporal9$', 'SinDigito!');
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    expect(await screen.findByText('Falta al menos un dígito.')).toBeInTheDocument();
    expect(changeMock).not.toHaveBeenCalled();
  });

  it('flujo feliz: 204 libera el gate y navega a /', async () => {
    changeMock.mockResolvedValue(undefined);
    renderChangePassword();

    fill('Temporal9$', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    await waitFor(() => {
      expect(changeMock).toHaveBeenCalledWith('Temporal9$', 'S3gura!2026');
    });
    expect(useAuthStore.getState().passwordChangeRequired).toBe(false);
    expect(await screen.findByTestId('home-route')).toBeInTheDocument();
  });

  it('un 429 muestra el mensaje traducido y los segundos de Retry-After', async () => {
    changeMock.mockRejectedValue(
      new AuthApiError({ code: 'RateLimitExceeded', status: 429, retryAfterSeconds: 45 }),
    );
    renderChangePassword();

    fill('Temporal9$', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      'Demasiados intentos. Espera antes de reintentar el cambio de contraseña.',
    );
    expect(alert).toHaveTextContent('Podrás reintentar el cambio en 45 s.');
    // El gate NO se libera en un fallo.
    expect(useAuthStore.getState().passwordChangeRequired).toBe(true);
  });

  it('un 401 InvalidCredentials se traduce como contraseña actual incorrecta', async () => {
    changeMock.mockRejectedValue(new AuthApiError({ code: 'InvalidCredentials', status: 401 }));
    renderChangePassword();

    fill('mala', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'La contraseña actual no es correcta.',
    );
    expect(useAuthStore.getState().passwordChangeRequired).toBe(true);
  });

  it('un código fuera de contrato cae en el mensaje genérico (sin texto técnico)', async () => {
    changeMock.mockRejectedValue(new AuthApiError({ code: 'SomethingWeird', status: 500 }));
    renderChangePassword();

    fill('Temporal9$', 'S3gura!2026');
    fireEvent.click(screen.getByRole('button', { name: 'Guardar contraseña' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'No se pudo cambiar la contraseña. Inténtalo de nuevo.',
    );
  });
});
