import { fireEvent, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { renderAppAt } from './render-app';

/**
 * Navegación y rutas de privacidad RGPD (spec 004 WEB-02/T8): el enlace
 * «Privacidad» del shell (patrón de «Seguridad»), `/settings/privacy` DENTRO de
 * `PasswordChangeGate → TwoFactorGate → AppLayout` (con sesión, gateado por 2FA
 * como el resto de la app) y `/account-deleted` como pantalla PÚBLICA fuera de
 * los gates (tras el borrado ya no hay sesión que mostrar).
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

// El feature de privacidad no debe tocar red en estos tests de ruteo.
vi.mock('../features/privacy/api/privacy-api', () => ({
  privacyApi: {
    exportData: vi.fn(),
    deleteAccount: vi.fn(),
  },
}));

const refreshMock = vi.mocked(authApi.refresh);

const AUTHENTICATED = {
  accessToken: 'jwt',
  status: 'authenticated',
  sessionId: 'sess-nav',
  passwordChangeRequired: false,
  twoFactorRequired: false,
  twoFactorEnabled: false,
  twoFactorChallenge: null,
} as const;

beforeEach(() => {
  refreshMock.mockReset();
  refreshMock.mockRejectedValue(new AuthApiError({ code: 'MissingRefreshToken', status: 401 }));
  useAuthStore.setState({
    ...AUTHENTICATED,
    accessToken: null,
    status: 'anonymous',
    sessionId: null,
  });
});

describe('navegación de privacidad (WEB-02)', () => {
  it('con sesión autenticada el shell muestra el enlace «Privacidad»', () => {
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/settings/privacy');

    expect(
      screen.getByRole('heading', { level: 2, name: 'Privacidad de la cuenta' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Privacidad' })).toHaveAttribute(
      'href',
      '/settings/privacy',
    );
  });

  it('sesión anónima en /settings/privacy redirige a /login (sin consultar datos)', () => {
    renderAppAt('/settings/privacy');

    expect(screen.getByRole('heading', { name: 'Iniciar sesión' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Privacidad de la cuenta' })).not.toBeInTheDocument();
  });

  it('admin gateado por 2FA no llega a privacidad: TwoFactorGate desvía a /settings/security', () => {
    useAuthStore.setState({ ...AUTHENTICATED, twoFactorRequired: true, twoFactorEnabled: false });

    renderAppAt('/settings/privacy');

    expect(
      screen.getByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Descargar mis datos' })).not.toBeInTheDocument();
  });

  it('/account-deleted es pública: sin sesión muestra la confirmación y salida a /login', async () => {
    renderAppAt('/account-deleted');

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Cuenta eliminada' }),
    ).toBeInTheDocument();
    const back = screen.getByRole('link', { name: 'Volver a iniciar sesión' });
    fireEvent.click(back);
    expect(await screen.findByRole('heading', { name: 'Iniciar sesión' })).toBeInTheDocument();
  });
});
