import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi, type LoginResult } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { LoginForm } from '../features/auth/components/LoginForm';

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

function fillForm(email: string, password: string): void {
  fireEvent.change(screen.getByLabelText('Correo electrónico'), { target: { value: email } });
  fireEvent.change(screen.getByLabelText('Contraseña'), { target: { value: password } });
}

function submit(): void {
  fireEvent.click(screen.getByRole('button', { name: 'Entrar' }));
}

/**
 * LoginForm (tarea 5.3): validación zod, submit al store y errores del backend
 * traducidos por código estable, con la espera de lockout/rate-limit.
 */
describe('LoginForm (tarea 5.3)', () => {
  beforeEach(() => {
    loginMock.mockReset();
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      passwordChangeRequired: false,
      twoFactorRequired: false,
      twoFactorEnabled: false,
      twoFactorChallenge: null,
    });
  });

  it('un submit válido llama a login y avisa del éxito', async () => {
    loginMock.mockResolvedValue({
      kind: 'session',
      tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: false },
    });
    const onSuccess = vi.fn();
    render(<LoginForm onSuccess={onSuccess} />);

    fillForm('admin@fixedfy.test', 'Admin123!');
    submit();

    await waitFor(() => {
      expect(loginMock).toHaveBeenCalledWith({
        email: 'admin@fixedfy.test',
        password: 'Admin123!',
      });
    });
    await waitFor(() => {
      expect(onSuccess).toHaveBeenCalledTimes(1);
    });
  });

  it('muestra el estado de envío mientras el login está en curso', async () => {
    let resolveLogin: ((tokens: LoginResult) => void) | undefined;
    loginMock.mockImplementation(
      () =>
        new Promise<LoginResult>((resolve) => {
          resolveLogin = resolve;
        }),
    );
    render(<LoginForm />);

    fillForm('admin@fixedfy.test', 'Admin123!');
    submit();

    const pending = await screen.findByRole('button', { name: 'Iniciando sesión…' });
    expect(pending).toBeDisabled();

    act(() => {
      resolveLogin?.({
        kind: 'session',
        tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: false },
      });
    });
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Entrar' })).toBeEnabled();
    });
  });

  it('traduce InvalidCredentials al español', async () => {
    loginMock.mockRejectedValue(new AuthApiError({ code: 'InvalidCredentials', status: 401 }));
    render(<LoginForm />);

    fillForm('admin@fixedfy.test', 'mala');
    submit();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Correo o contraseña incorrectos.');
    expect(useAuthStore.getState().status).toBe('anonymous');
  });

  it('zod bloquea email inválido y password vacía, enfocando el primer error', async () => {
    render(<LoginForm />);

    fireEvent.change(screen.getByLabelText('Correo electrónico'), {
      target: { value: 'no-es-un-email' },
    });
    fireEvent.change(screen.getByLabelText('Contraseña'), { target: { value: '' } });
    submit();

    expect(await screen.findByText('Introduce un correo electrónico válido.')).toBeInTheDocument();
    expect(screen.getByText('Introduce tu contraseña.')).toBeInTheDocument();
    expect(loginMock).not.toHaveBeenCalled();
    await waitFor(() => {
      expect(screen.getByLabelText('Correo electrónico')).toHaveFocus();
    });
  });

  it('AccountLocked muestra el mensaje y los segundos de espera', async () => {
    loginMock.mockRejectedValue(
      new AuthApiError({ code: 'AccountLocked', status: 403, retryAfterSeconds: 900 }),
    );
    render(<LoginForm />);

    fillForm('admin@fixedfy.test', 'mala');
    submit();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      'La cuenta está bloqueada temporalmente por demasiados intentos fallidos.',
    );
    expect(alert).toHaveTextContent('Podrás reintentar en 900 s.');
    expect(alert).toHaveFocus();
  });

  it('RateLimitExceeded muestra el mensaje y la espera de Retry-After', async () => {
    loginMock.mockRejectedValue(
      new AuthApiError({ code: 'RateLimitExceeded', status: 429, retryAfterSeconds: 120 }),
    );
    render(<LoginForm />);

    fillForm('admin@fixedfy.test', 'mala');
    submit();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Demasiados intentos de acceso. Espera antes de volver a intentarlo.');
    expect(alert).toHaveTextContent('Podrás reintentar en 120 s.');
  });
});
