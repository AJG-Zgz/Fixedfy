import { screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { renderAppAt } from './render-app';

/**
 * Rutas y navegación de la taxonomía (spec 005 T5): el enlace «Taxonomía» del
 * shell, `/settings/taxonomy` DENTRO de `PasswordChangeGate → TwoFactorGate →
 * AppLayout` (misma familia /settings/* que 004) y el redirect de sesión
 * anónima. Mismo harness de ruteo que `privacy-nav.test.tsx`; se mockean las
 * capas API para no tocar red (la sonda admin y las listas responden vacío).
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

vi.mock('../features/taxonomy/api/taxonomy-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/taxonomy/api/taxonomy-api')>();
  return {
    ...actual,
    taxonomyApi: {
      listCategories: vi.fn().mockResolvedValue([]),
      createCategory: vi.fn(),
      updateCategory: vi.fn(),
      listPriorities: vi.fn().mockResolvedValue([]),
      createPriority: vi.fn(),
      updatePriority: vi.fn(),
    },
  };
});

vi.mock('../features/users/api/users-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/users/api/users-api')>();
  return {
    ...actual,
    usersApi: {
      listUsers: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
      inviteUser: vi.fn(),
      manageUser: vi.fn(),
    },
  };
});

const refreshMock = vi.mocked(authApi.refresh);

const AUTHENTICATED = {
  accessToken: 'jwt',
  status: 'authenticated',
  sessionId: 'sess-tax-nav',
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

describe('navegación de taxonomía (spec 005 T5)', () => {
  it('con sesión autenticada el shell muestra el enlace «Taxonomía» y monta la pantalla', async () => {
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/settings/taxonomy');

    expect(
      await screen.findByRole('heading', { level: 2, name: 'Taxonomía de la organización' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Taxonomía' })).toHaveAttribute(
      'href',
      '/settings/taxonomy',
    );
  });

  it('sesión anónima en /settings/taxonomy redirige a /login (sin consultar datos)', () => {
    renderAppAt('/settings/taxonomy');

    expect(screen.getByRole('heading', { name: 'Iniciar sesión' })).toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'Taxonomía de la organización' }),
    ).not.toBeInTheDocument();
  });

  it('admin gateado por 2FA no llega a taxonomía: TwoFactorGate desvía a /settings/security', async () => {
    useAuthStore.setState({ ...AUTHENTICATED, twoFactorRequired: true, twoFactorEnabled: false });

    renderAppAt('/settings/taxonomy');

    expect(
      await screen.findByRole('heading', { level: 2, name: 'Seguridad de la cuenta' }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'Taxonomía de la organización' }),
    ).not.toBeInTheDocument();
  });
});
