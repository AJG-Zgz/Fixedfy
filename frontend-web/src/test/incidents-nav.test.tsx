import { screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';
import { incidentsApi } from '../features/incidents/api/incidents-api';
import { renderAppAt } from './render-app';

/**
 * Rutas y navegación de incidencias (spec 006 T5): el enlace «Incidencias» del
 * shell — visible a TODA sesión autenticada (D3, board compartido: Reporter,
 * Agent y Admin tienen `Incident:View`; no hay gate de UI por rol)—, las rutas
 * `/incidents`, `/incidents/new` y `/incidents/:id` DENTRO de
 * `PasswordChangeGate → TwoFactorGate → AppLayout` (patrón de 004/005) y el
 * redirect de sesión anónima. Mismo harness que `taxonomy-nav.test.tsx`; se
 * mockean las capas API para no tocar red.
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

vi.mock('../features/incidents/api/incidents-api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../features/incidents/api/incidents-api')>();
  return {
    ...actual,
    incidentsApi: {
      listIncidents: vi.fn().mockResolvedValue({ items: [], page: 1, pageSize: 20, totalCount: 0 }),
      createIncident: vi.fn(),
      getIncident: vi.fn(),
    },
  };
});

const refreshMock = vi.mocked(authApi.refresh);

const AUTHENTICATED = {
  accessToken: 'jwt',
  status: 'authenticated',
  sessionId: 'sess-inc-nav',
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

describe('navegación de incidencias (spec 006 T5)', () => {
  it('con sesión la entrada «Incidencias» está en el nav y /incidents monta el board', async () => {
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/incidents');

    expect(await screen.findByRole('heading', { level: 2, name: 'Incidencias' })).toBeInTheDocument();
    const link = screen.getByRole('link', { name: 'Incidencias' });
    expect(link).toHaveAttribute('href', '/incidents');
    // La lista se pide una sola vez al montar el board.
    await waitFor(() => {
      expect(vi.mocked(incidentsApi.listIncidents)).toHaveBeenCalledWith({ page: 1, pageSize: 20 });
    });
  });

  it('/incidents/new monta el formulario dentro del shell', async () => {
    useAuthStore.setState(AUTHENTICATED);

    renderAppAt('/incidents/new');

    expect(await screen.findByRole('heading', { level: 2, name: 'Nueva incidencia' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 3, name: 'Reportar incidencia' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Incidencias' })).toBeInTheDocument();
  });

  it('sesión anónima en /incidents redirige a /login sin consultar datos', () => {
    renderAppAt('/incidents');

    expect(screen.getByRole('heading', { name: 'Iniciar sesión' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 2, name: 'Incidencias' })).not.toBeInTheDocument();
    expect(incidentsApi.listIncidents).not.toHaveBeenCalled();
  });
});
