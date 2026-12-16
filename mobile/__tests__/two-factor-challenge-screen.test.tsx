/**
 * MOB-01 (spec 004 US-2) — pantalla de challenge 2FA: validación local
 * (TOTP/recuperación), errores del contrato BE-04 (400 reintento, 401 uniforme
 * muerto, 403 Locked, 429 con Retry-After) y cancelación. RTL 14: asíncrono.
 */
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import React from 'react';

import { AuthApiError } from '@/features/auth/auth-errors';
import { i18n } from '@/i18n';
import type { TwoFactorChallenge } from '@/features/auth/auth-api';
import { TwoFactorChallengeScreen } from '@/screens/two-factor-challenge-screen';

jest.setTimeout(30000);

const CHALLENGE: TwoFactorChallenge = { twoFactorToken: 'reto-opaco', expiresIn: 300 };

describe('TwoFactorChallengeScreen (spec 004 MOB-01)', () => {
  const originalLng = i18n.language;

  beforeEach(async () => {
    await i18n.changeLanguage('es');
  });

  afterAll(async () => {
    await i18n.changeLanguage(originalLng);
  });

  it('muestra título, descripción y caducidad traducidos (ES)', async () => {
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={jest.fn()} onCancel={jest.fn()} />,
    );

    expect(screen.getByText('Verificación en dos pasos')).toBeTruthy();
    expect(
      screen.getByText('Introduce el código de tu aplicación de autenticación o un código de recuperación.'),
    ).toBeTruthy();
    expect(screen.getByText('Este desafío caduca en unos 5 minutos.')).toBeTruthy();
  });

  it('traduce la pantalla a EN (paridad de recursos)', async () => {
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={jest.fn()} onCancel={jest.fn()} />,
    );
    // El cambio de idioma re-renderiza el árbol MONTADO: debe ir en act().
    await act(async () => {
      await i18n.changeLanguage('en');
    });

    expect(await screen.findByText('Two-step verification')).toBeTruthy();
    // En el formulario vivo el escape es «cancelar»; «volver a iniciar sesión»
    // solo aparece en el estado muerto (lo cubre el test del 401).
    expect(screen.getByTestId('two-factor-cancel').props.accessibilityLabel).toBe(
      'Cancel and go back',
    );
  });

  it('rechaza formatos inválidos sin llamar a la API', async () => {
    const onVerify = jest.fn();
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={onVerify} onCancel={jest.fn()} />,
    );

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '12ab');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    expect(await screen.findByText('El código debe tener 6 dígitos o tener el formato xxxxx-xxxxx.')).toBeTruthy();
    expect(onVerify).not.toHaveBeenCalled();
  });

  it('acepta TOTP de 6 dígitos', async () => {
    const onVerify = jest.fn(async () => undefined);
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={onVerify} onCancel={jest.fn()} />,
    );

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));
    await waitFor(() => {
      expect(onVerify).toHaveBeenCalledWith('123456');
    });
  });

  it('acepta código de recuperación xxxxx-xxxxx', async () => {
    const onVerify = jest.fn(async () => undefined);
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={onVerify} onCancel={jest.fn()} />,
    );

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), 'ABCDE-FGHIJ');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));
    await waitFor(() => {
      expect(onVerify).toHaveBeenCalledWith('ABCDE-FGHIJ');
    });
  });

  it('400 TwoFactorCodeInvalid: error traducido, campo limpio y reintento posible', async () => {
    const onVerify = jest.fn(async () => {
      throw new AuthApiError({ code: 'TwoFactorCodeInvalid', status: 400 });
    });
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={onVerify} onCancel={jest.fn()} />,
    );

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '000000');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    expect(await screen.findByText('Código de verificación no válido. Vuelve a intentarlo.')).toBeTruthy();
    // El campo queda vacío para el reintento (patrón WEB-01).
    const inputProps = screen.getByTestId('two-factor-code').props as unknown as { value?: string };
    expect(inputProps.value ?? '').toBe('');
    // La pantalla sigue viva (el desafío NO murió).
    expect(screen.getByTestId('two-factor-challenge-screen')).toBeTruthy();
  });

  it('401 uniforme: mensaje único «enlace o código inválido» + volver a login', async () => {
    const onVerify = jest.fn(async () => {
      throw new AuthApiError({ code: 'TwoFactorTokenInvalid', status: 401 });
    });
    const onCancel = jest.fn();
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={onVerify} onCancel={onCancel} />,
    );

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    const alert = await screen.findByTestId('two-factor-dead-alert');
    expect(alert).toBeTruthy();
    expect(
      screen.getByText('El enlace de verificación o el código ya no son válidos. Vuelve a iniciar sesión.'),
    ).toBeTruthy();
    expect(screen.queryByTestId('two-factor-code')).toBeNull();

    await fireEvent.press(screen.getByTestId('two-factor-relogin'));
    expect(onCancel).toHaveBeenCalledTimes(1);
  });

  it('403 TwoFactorLocked: mensaje propio + salida a login', async () => {
    const onVerify = jest.fn(async () => {
      throw new AuthApiError({ code: 'TwoFactorLocked', status: 403 });
    });
    const onCancel = jest.fn();
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={onVerify} onCancel={onCancel} />,
    );

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    await screen.findByTestId('two-factor-dead-alert');
    expect(
      screen.getByText('Demasiados intentos fallidos. Vuelve a iniciar sesión para recibir un enlace nuevo.'),
    ).toBeTruthy();

    await fireEvent.press(screen.getByTestId('two-factor-relogin'));
    expect(onCancel).toHaveBeenCalledTimes(1);
  });

  it('429: mensaje rateLimit + cuenta atrás Retry-After y submit bloqueado', async () => {
    const onVerify = jest.fn(async () => {
      throw new AuthApiError({ code: 'RateLimitExceeded', status: 429, retryAfterSeconds: 30 });
    });
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={onVerify} onCancel={jest.fn()} />,
    );

    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '123456');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));

    await screen.findByText('Demasiados intentos. Espera antes de volver a intentarlo.');
    expect(screen.getByTestId('two-factor-retry').props.children).toMatch(
      /^Podrás reintentar en \d+ s\.$/u,
    );

    // Durante la espera el reintento está bloqueado (no se abusa del rate limit).
    await fireEvent.changeText(screen.getByTestId('two-factor-code'), '654321');
    await fireEvent.press(screen.getByTestId('two-factor-verify'));
    expect(onVerify).toHaveBeenCalledTimes(1);
  });

  it('cancelar descarta el desafío vía onCancel', async () => {
    const onCancel = jest.fn();
    await render(
      <TwoFactorChallengeScreen challenge={CHALLENGE} onVerify={jest.fn()} onCancel={onCancel} />,
    );

    await fireEvent.press(screen.getByTestId('two-factor-cancel'));
    expect(onCancel).toHaveBeenCalledTimes(1);
  });
});
