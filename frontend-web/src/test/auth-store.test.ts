import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';

vi.mock('../features/auth/api/auth-api', () => ({
  authApi: {
    login: vi.fn(),
    refresh: vi.fn(),
    logout: vi.fn(),
  },
}));

const loginMock = vi.mocked(authApi.login);
const refreshMock = vi.mocked(authApi.refresh);
const logoutMock = vi.mocked(authApi.logout);

/**
 * Estado de sesión (tarea 5.2): token SOLO en memoria, transiciones de status y
 * refresh que nunca lanza (el arranque silencioso no rompe la app).
 */
describe('auth-store (tarea 5.2)', () => {
  beforeEach(() => {
    loginMock.mockReset();
    refreshMock.mockReset();
    logoutMock.mockReset();
    useAuthStore.setState({ accessToken: null, status: 'anonymous' });
    localStorage.clear();
    sessionStorage.clear();
  });

  it('login guarda el access token en memoria y marca authenticated', async () => {
    loginMock.mockResolvedValue({ accessToken: 'jwt-en-memoria', expiresIn: 900 });

    await useAuthStore.getState().login('admin@fixedfy.test', 'Admin123!');

    expect(loginMock).toHaveBeenCalledWith({
      email: 'admin@fixedfy.test',
      password: 'Admin123!',
    });
    expect(useAuthStore.getState()).toMatchObject({
      accessToken: 'jwt-en-memoria',
      status: 'authenticated',
    });
    // Nunca se persiste en Web Storage (ASVS: el access token es volátil).
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });

  it('login fallido deja la sesión anónima y propaga el error normalizado', async () => {
    const failure = new AuthApiError({ code: 'InvalidCredentials', status: 401 });
    loginMock.mockRejectedValue(failure);

    await expect(useAuthStore.getState().login('admin@fixedfy.test', 'mala')).rejects.toBe(
      failure,
    );

    expect(useAuthStore.getState()).toMatchObject({ accessToken: null, status: 'anonymous' });
  });

  it('refresh exitoso sustituye el token y devuelve el nuevo access token', async () => {
    refreshMock.mockResolvedValue({ accessToken: 'jwt-rotado', expiresIn: 900 });

    const token = await useAuthStore.getState().refresh();

    expect(token).toBe('jwt-rotado');
    expect(useAuthStore.getState()).toMatchObject({
      accessToken: 'jwt-rotado',
      status: 'authenticated',
    });
  });

  it('refresh fallido devuelve null y no lanza (arranque silencioso)', async () => {
    refreshMock.mockRejectedValue(new AuthApiError({ code: 'MissingRefreshToken', status: 401 }));

    await expect(useAuthStore.getState().refresh()).resolves.toBeNull();

    expect(useAuthStore.getState()).toMatchObject({ accessToken: null, status: 'anonymous' });
  });

  it('logout revoca la sesión remota y limpia siempre el estado local', async () => {
    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated' });
    logoutMock.mockResolvedValue(undefined);

    await useAuthStore.getState().logout(true);

    expect(logoutMock).toHaveBeenCalledWith(true);
    expect(useAuthStore.getState()).toMatchObject({ accessToken: null, status: 'anonymous' });
  });

  it('logout limpia la sesión aunque el backend falle', async () => {
    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated' });
    logoutMock.mockRejectedValue(new AuthApiError({ code: 'NetworkError', status: 0 }));

    await useAuthStore.getState().logout();

    expect(useAuthStore.getState()).toMatchObject({ accessToken: null, status: 'anonymous' });
  });

  it('logout sin token no llama al backend (nada que autorizar)', async () => {
    await useAuthStore.getState().logout();

    expect(logoutMock).not.toHaveBeenCalled();
    expect(useAuthStore.getState().status).toBe('anonymous');
  });
});
