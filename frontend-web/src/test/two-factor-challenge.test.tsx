import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { TwoFactorChallengePage } from '../features/auth/two-factor/pages/TwoFactorChallengePage';

/**
 * Challenge de login en dos pasos (spec 004 US-2, WEB-01): montaje condicionado
 * al desafío en memoria, éxito → sesión normal, `401 TwoFactorTokenInvalid`
 * uniforme y `403 TwoFactorLocked` con salida «volver a iniciar sesión», 400
 * reintentable y `429` con Retry-After traducido.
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

const verifyMock = vi.mocked(authApi.verifyTwoFactor);

function seedChallenge(): void {
  useAuthStore.setState({
    accessToken: null,
    status: 'anonymous',
    sessionId: null,
    passwordChangeRequired: false,
    twoFactorRequired: false,
    twoFactorEnabled: true,
    twoFactorChallenge: {
      twoFactorToken: 'chal-test',
      expiresIn: 300,
      expiresAt: Date.now() + 300_000,
    },
  });
}

function renderChallenge() {
  return render(
    <MemoryRouter initialEntries={['/login/2fa']}>
      <Routes>
        <Route path="/login/2fa" element={<TwoFactorChallengePage />} />
        <Route path="/login" element={<div data-testid="login-route" />} />
        <Route path="/" element={<div data-testid="home-route" />} />
      </Routes>
    </MemoryRouter>,
  );
}

function submitCode(code: string): void {
  fireEvent.change(screen.getByLabelText('Código de verificación'), { target: { value: code } });
  fireEvent.click(screen.getByRole('button', { name: 'Verificar' }));
}

beforeEach(() => {
  verifyMock.mockReset();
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

describe('TwoFactorChallengePage (US-2, WEB-01)', () => {
  it('sin desafío en memoria redirige a /login (el token no se persiste)', () => {
    renderChallenge();
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
  });

  it('con desafío renderiza el formulario accesible con input OTP y hint de caducidad', () => {
    seedChallenge();
    renderChallenge();

    expect(
      screen.getByRole('heading', { level: 1, name: 'Verificación en dos pasos' }),
    ).toBeInTheDocument();
    const input = screen.getByLabelText('Código de verificación');
    expect(input).toHaveClass('input', 'input--otp');
    expect(input).toHaveAttribute('autocomplete', 'one-time-code');
    expect(screen.getByText(/caduca en unos 5 minutos/i)).toBeInTheDocument();
  });

  it('sesión ya autenticada redirige a /', () => {
    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated' });
    renderChallenge();
    expect(screen.getByTestId('home-route')).toBeInTheDocument();
  });

  it('código TOTP válido abre la sesión y navega a /', async () => {
    seedChallenge();
    verifyMock.mockResolvedValue({
      accessToken: 'jwt-post-2fa',
      expiresIn: 900,
      passwordChangeRequired: false,
    });
    renderChallenge();

    submitCode('123456');

    await waitFor(() => {
      expect(screen.getByTestId('home-route')).toBeInTheDocument();
    });
    expect(verifyMock).toHaveBeenCalledWith('chal-test', '123456');
    expect(useAuthStore.getState()).toMatchObject({
      accessToken: 'jwt-post-2fa',
      status: 'authenticated',
      twoFactorChallenge: null,
    });
  });

  it('acepta también un código de recuperación (xxxxx-xxxxx)', async () => {
    seedChallenge();
    verifyMock.mockResolvedValue({
      accessToken: 'jwt-rec',
      expiresIn: 900,
      passwordChangeRequired: false,
    });
    renderChallenge();

    submitCode('ABCDE-12345');

    await waitFor(() => {
      expect(verifyMock).toHaveBeenCalledWith('chal-test', 'ABCDE-12345');
    });
  });

  it('400 TwoFactorCodeInvalid muestra error reintentable y conserva el desafío', async () => {
    seedChallenge();
    verifyMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorCodeInvalid', status: 400 }));
    renderChallenge();

    submitCode('000000');

    expect(await screen.findByText('El código no es válido o ya fue usado.')).toBeInTheDocument();
    expect(screen.getByLabelText('Código de verificación')).toHaveAttribute('aria-invalid', 'true');
    expect(useAuthStore.getState().twoFactorChallenge).not.toBeNull();
    // El formulario sigue operativo (no se mostró el estado de enlace muerto).
    expect(screen.getByRole('button', { name: 'Verificar' })).toBeInTheDocument();
  });

  it('401 uniforme muestra «enlace inválido» con salida a re-login y limpia el desafío al salir', async () => {
    seedChallenge();
    verifyMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorTokenInvalid', status: 401 }));
    renderChallenge();

    submitCode('123456');

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      'El enlace de verificación o el código ya no son válidos. Vuelve a iniciar sesión.',
    );
    expect(alert).toHaveFocus();

    fireEvent.click(screen.getByRole('button', { name: 'Volver a iniciar sesión' }));
    expect(screen.getByTestId('login-route')).toBeInTheDocument();
    expect(useAuthStore.getState().twoFactorChallenge).toBeNull();
  });

  it('403 TwoFactorLocked informa del bloqueo y ofrece login nuevo', async () => {
    seedChallenge();
    verifyMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorLocked', status: 403 }));
    renderChallenge();

    submitCode('111111');

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      'Demasiados intentos fallidos. Vuelve a iniciar sesión para recibir un enlace nuevo.',
    );
    expect(screen.getByRole('button', { name: 'Volver a iniciar sesión' })).toBeInTheDocument();
  });

  it('429 muestra los segundos de Retry-After y permite reintentar', async () => {
    seedChallenge();
    verifyMock.mockRejectedValue(
      new AuthApiError({ code: 'RateLimitExceeded', status: 429, retryAfterSeconds: 90 }),
    );
    renderChallenge();

    submitCode('123456');

    expect(await screen.findByText('Podrás reintentar en 90 s.')).toBeInTheDocument();
    expect(screen.getByLabelText('Código de verificación')).toBeInTheDocument();
  });

  it('zod rechaza formatos imposibles antes de llamar al backend', async () => {
    seedChallenge();
    renderChallenge();

    submitCode('abc');

    expect(
      await screen.findByText(
        'Introduce un código de 6 dígitos o de recuperación (formato XXXXX-XXXXX).',
      ),
    ).toBeInTheDocument();
    expect(verifyMock).not.toHaveBeenCalled();
    await act(async () => {
      // Estabiliza microtasks del form antes del fin del test.
    });
  });
});
