/**
 * T6.3 — pantalla de login: submit contra la API y traducción de errores
 * ProblemDetails por `code` estable. RTL 14: render/fireEvent son asíncronos.
 * MOB-01 (spec 004): la rama `two-factor-required` abre el challenge en el
 * propio estado de la pantalla (sin persistir el desafío).
 *
 * `auth-service` se mockea: el objetivo de la pantalla es la interacción de UI,
 * no la red (el flujo completo login→challenge→sesión se prueba en
 * `two-factor-flow.test.tsx`).
 */
import { fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import React from 'react';

import { AuthApiError } from '@/features/auth/auth-errors';
import { completeTwoFactorSignIn, signIn } from '@/features/auth/auth-service';
import { i18n } from '@/i18n';
import { LoginScreen } from '@/screens/login-screen';

// suites RTL en frío: el arranque de la transformación RN consume el timeout
// por defecto (5 s) en `jest` con todas las suites en paralelo.
jest.setTimeout(30000);

jest.mock('@/features/auth/auth-service', () => ({
  signIn: jest.fn(),
  completeTwoFactorSignIn: jest.fn(),
  signOut: jest.fn(),
  bootstrapSession: jest.fn(async () => false),
  getAccessToken: jest.fn(() => null),
}));

const signInMock = signIn as jest.MockedFunction<typeof signIn>;
const completeTwoFactorMock = completeTwoFactorSignIn as jest.MockedFunction<
  typeof completeTwoFactorSignIn
>;

const CHALLENGE = { twoFactorToken: 'reto-opaco-2fa', expiresIn: 300 } as const;

async function submitLogin(email = 'admin@fixedfy.test', password = 'Admin123!') {
  await fireEvent.changeText(screen.getByTestId('login-email'), email);
  await fireEvent.changeText(screen.getByTestId('login-password'), password);
  await fireEvent.press(screen.getByTestId('login-submit'));
}

describe('LoginScreen (spec 002 T6.3)', () => {
  const originalLng = i18n.language;

  beforeEach(async () => {
    jest.clearAllMocks();
    await i18n.changeLanguage('es');
  });

  afterAll(async () => {
    await i18n.changeLanguage(originalLng);
  });

  it('LoginScreen_Submit_CallsApi', async () => {
    signInMock.mockResolvedValueOnce({ kind: 'session', tokens: { accessToken: 'jwt', expiresIn: 900 } });
    const onSuccess = jest.fn();

    await render(<LoginScreen onSuccess={onSuccess} />);
    await submitLogin();

    await waitFor(() => {
      expect(signInMock).toHaveBeenCalledWith({
        email: 'admin@fixedfy.test',
        password: 'Admin123!',
      });
    });
    await waitFor(() => {
      expect(onSuccess).toHaveBeenCalledTimes(1);
    });
  });

  it('LoginScreen_ShowsError: InvalidCredentials traducido por code', async () => {
    signInMock.mockRejectedValueOnce(new AuthApiError({ code: 'InvalidCredentials', status: 401 }));

    await render(<LoginScreen />);
    await submitLogin('admin@fixedfy.test', 'incorrecta');

    expect(await screen.findByText('Correo o contraseña incorrectos.')).toBeTruthy();
    expect(screen.getByTestId('login-error')).toBeTruthy();
  });

  it('muestra la espera de reintento de AccountLocked', async () => {
    signInMock.mockRejectedValueOnce(
      new AuthApiError({ code: 'AccountLocked', status: 403, retryAfterSeconds: 30 }),
    );

    await render(<LoginScreen />);
    await submitLogin();

    expect(
      await screen.findByText('La cuenta está bloqueada temporalmente por demasiados intentos fallidos.'),
    ).toBeTruthy();
    expect(screen.getByText('Podrás reintentar en 30 s.')).toBeTruthy();
  });

  it('valida el formulario antes de llamar a la API', async () => {
    await render(<LoginScreen />);
    await fireEvent.press(screen.getByTestId('login-submit'));

    expect(await screen.findByText('Introduce un correo electrónico válido.')).toBeTruthy();
    expect(signInMock).not.toHaveBeenCalled();
  });
});

describe('LoginScreen — challenge 2FA (spec 004 MOB-01)', () => {
  const originalLng = i18n.language;

  beforeEach(async () => {
    jest.clearAllMocks();
    await i18n.changeLanguage('es');
  });

  afterAll(async () => {
    await i18n.changeLanguage(originalLng);
  });

  it('login con two-factor-required abre la pantalla de challenge (estado de flujo)', async () => {
    signInMock.mockResolvedValueOnce({ kind: 'two-factor-challenge', challenge: CHALLENGE });
    const onSuccess = jest.fn();

    await render(<LoginScreen onSuccess={onSuccess} />);
    await submitLogin();

    expect(await screen.findByTestId('two-factor-challenge-screen')).toBeTruthy();
    expect(screen.queryByTestId('login-screen')).toBeNull();
    // Todavía NO hay sesión: onSuccess (gate de navegación) no se dispara.
    expect(onSuccess).not.toHaveBeenCalled();
  });

  it('verify correcto establece la sesión por auth-service y descarta el challenge', async () => {
    signInMock.mockResolvedValueOnce({ kind: 'two-factor-challenge', challenge: CHALLENGE });
    completeTwoFactorMock.mockResolvedValueOnce(undefined);
    const onSuccess = jest.fn();

    await render(<LoginScreen onSuccess={onSuccess} />);
    await submitLogin();
    await screen.findByTestId('two-factor-challenge-screen');

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    await waitFor(() => {
      expect(completeTwoFactorMock).toHaveBeenCalledWith('reto-opaco-2fa', '123456');
    });
    await waitFor(() => {
      expect(onSuccess).toHaveBeenCalledTimes(1);
    });
    // El flujo volvió al login normal (el gate navegaría con sesión real).
    expect(await screen.findByTestId('login-screen')).toBeTruthy();
  });

  it('cancelar descarta el desafío y devuelve al login', async () => {
    signInMock.mockResolvedValueOnce({ kind: 'two-factor-challenge', challenge: CHALLENGE });

    await render(<LoginScreen />);
    await submitLogin();
    await screen.findByTestId('two-factor-challenge-screen');

    await fireEvent.press(screen.getByTestId('two-factor-cancel'));

    expect(await screen.findByTestId('login-screen')).toBeTruthy();
    expect(completeTwoFactorMock).not.toHaveBeenCalled();

    // Re-login: un nuevo submit genera un nuevo desafío (el anterior se olvidó).
    signInMock.mockResolvedValueOnce({ kind: 'two-factor-challenge', challenge: { ...CHALLENGE, twoFactorToken: 'otro-reto' } });
    await submitLogin();
    await screen.findByTestId('two-factor-challenge-screen');
    expect(signInMock).toHaveBeenCalledTimes(2);
  });

  it('401 uniforme durante el verify deja el desafío muerto con salida a login', async () => {
    signInMock.mockResolvedValueOnce({ kind: 'two-factor-challenge', challenge: CHALLENGE });
    completeTwoFactorMock.mockRejectedValueOnce(
      new AuthApiError({ code: 'TwoFactorTokenInvalid', status: 401 }),
    );

    await render(<LoginScreen />);
    await submitLogin();
    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    expect(await screen.findByTestId('two-factor-dead-alert')).toBeTruthy();
    await fireEvent.press(screen.getByTestId('two-factor-relogin'));
    expect(await screen.findByTestId('login-screen')).toBeTruthy();
  });
});
