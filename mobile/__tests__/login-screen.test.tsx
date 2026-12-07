/**
 * T6.3 — pantalla de login: submit contra la API y traducción de errores
 * ProblemDetails por `code` estable. RTL 14: render/fireEvent son asíncronos.
 *
 * `auth-service` se mockea: el objetivo de la pantalla es la interacción de UI,
 * no la red (la composición se prueba en session-store / api-client).
 */
import { fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import React from 'react';

import { AuthApiError } from '@/features/auth/auth-errors';
import { signIn } from '@/features/auth/auth-service';
import { i18n } from '@/i18n';
import { LoginScreen } from '@/screens/login-screen';

jest.mock('@/features/auth/auth-service', () => ({
  signIn: jest.fn(),
  signOut: jest.fn(),
  bootstrapSession: jest.fn(async () => false),
  getAccessToken: jest.fn(() => null),
}));

const signInMock = signIn as jest.MockedFunction<typeof signIn>;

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
    signInMock.mockResolvedValueOnce(undefined);
    const onSuccess = jest.fn();

    await render(<LoginScreen onSuccess={onSuccess} />);
    await fireEvent.changeText(screen.getByTestId('login-email'), 'admin@fixedfy.test');
    await fireEvent.changeText(screen.getByTestId('login-password'), 'Admin123!');
    await fireEvent.press(screen.getByTestId('login-submit'));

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
    await fireEvent.changeText(screen.getByTestId('login-email'), 'admin@fixedfy.test');
    await fireEvent.changeText(screen.getByTestId('login-password'), 'incorrecta');
    await fireEvent.press(screen.getByTestId('login-submit'));

    expect(await screen.findByText('Correo o contraseña incorrectos.')).toBeTruthy();
    expect(screen.getByTestId('login-error')).toBeTruthy();
  });

  it('muestra la espera de reintento de AccountLocked', async () => {
    signInMock.mockRejectedValueOnce(
      new AuthApiError({ code: 'AccountLocked', status: 403, retryAfterSeconds: 30 }),
    );

    await render(<LoginScreen />);
    await fireEvent.changeText(screen.getByTestId('login-email'), 'admin@fixedfy.test');
    await fireEvent.changeText(screen.getByTestId('login-password'), 'Admin123!');
    await fireEvent.press(screen.getByTestId('login-submit'));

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
