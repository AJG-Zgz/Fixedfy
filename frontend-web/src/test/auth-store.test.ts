import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';

vi.mock('../features/auth/api/auth-api', () => ({
  authApi: {
    login: vi.fn(),
    refresh: vi.fn(),
    logout: vi.fn(),
    changeOwnPassword: vi.fn(),
  },
}));

const loginMock = vi.mocked(authApi.login);
const refreshMock = vi.mocked(authApi.refresh);
const logoutMock = vi.mocked(authApi.logout);

/**
 * Estado de sesión (tarea 5.2; gate US-6 en spec 003 T7): token SOLO en
 * memoria, transiciones de status, refresh que nunca lanza (el arranque
 * silencioso no rompe la app) y el flag `passwordChangeRequired` del gate.
 */
describe('auth-store (tarea 5.2)', () => {
  beforeEach(() => {
    loginMock.mockReset();
    refreshMock.mockReset();
    logoutMock.mockReset();
    useAuthStore.setState({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
    });
    localStorage.clear();
    sessionStorage.clear();
  });

  it('login guarda el access token en memoria y marca authenticated', async () => {
    loginMock.mockResolvedValue({
      accessToken: 'jwt-en-memoria',
      expiresIn: 900,
      passwordChangeRequired: false,
    });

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
    refreshMock.mockResolvedValue({
      accessToken: 'jwt-rotado',
      expiresIn: 900,
      passwordChangeRequired: false,
    });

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

  // --- spec 003 (T7): gate de cambio de contraseña obligatorio (US-6/H6) ---

  it('login con password-change-required fija el flag del gate', async () => {
    loginMock.mockResolvedValue({
      accessToken: 'jwt',
      expiresIn: 900,
      passwordChangeRequired: true,
    });

    await useAuthStore.getState().login('invited@acme.test', 'Temporal9$');

    expect(useAuthStore.getState()).toMatchObject({
      status: 'authenticated',
      passwordChangeRequired: true,
    });
  });

  it('refresh propaga el flag del gate desde la respuesta', async () => {
    refreshMock.mockResolvedValue({
      accessToken: 'jwt',
      expiresIn: 900,
      passwordChangeRequired: true,
    });

    await useAuthStore.getState().refresh();

    expect(useAuthStore.getState().passwordChangeRequired).toBe(true);
  });

  it('markPasswordChangeRequired activa el gate y completePasswordChange lo libera', () => {
    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated' });

    useAuthStore.getState().markPasswordChangeRequired();
    expect(useAuthStore.getState().passwordChangeRequired).toBe(true);

    useAuthStore.getState().completePasswordChange();
    expect(useAuthStore.getState().passwordChangeRequired).toBe(false);
  });

  it('logout y expiración reinician el flag del gate (sin sesión no hay gate)', async () => {
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      passwordChangeRequired: true,
    });
    logoutMock.mockResolvedValue(undefined);

    await useAuthStore.getState().logout();
    expect(useAuthStore.getState().passwordChangeRequired).toBe(false);

    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      passwordChangeRequired: true,
    });
    useAuthStore.getState().expireSession();
    expect(useAuthStore.getState().passwordChangeRequired).toBe(false);
  });
});

describe('auth-store — identidad de sesión (WB-01/BK-04)', () => {
  it('login arranca una sesión nueva con sessionId no nulo', async () => {
    loginMock.mockResolvedValue({
      accessToken: 'jwt',
      expiresIn: 900,
      passwordChangeRequired: false,
    });

    await useAuthStore.getState().login('ana@acme.test', 'S3gura!2026');

    expect(useAuthStore.getState().sessionId).toBeTruthy();
  });

  it('logout anula el sessionId y un login posterior genera uno distinto', async () => {
    loginMock.mockResolvedValue({
      accessToken: 'jwt',
      expiresIn: 900,
      passwordChangeRequired: false,
    });
    logoutMock.mockResolvedValue(undefined);

    await useAuthStore.getState().login('ana@acme.test', 'S3gura!2026');
    const first = useAuthStore.getState().sessionId;
    expect(first).toBeTruthy();

    await useAuthStore.getState().logout();
    expect(useAuthStore.getState().sessionId).toBeNull();

    await useAuthStore.getState().login('ben@acme.test', 'S3gura!2026');
    const second = useAuthStore.getState().sessionId;
    // Identidad nueva por sesión: las query keys de A no pueden rehidratarse en B.
    expect(second).toBeTruthy();
    expect(second).not.toBe(first);
  });

  it('el refresh de arranque (desde anónimo) establece sessionId', async () => {
    refreshMock.mockResolvedValue({
      accessToken: 'jwt',
      expiresIn: 900,
      passwordChangeRequired: false,
    });

    await useAuthStore.getState().refresh();

    expect(useAuthStore.getState().sessionId).toBeTruthy();
  });

  it('el refresh silencioso intra-sesión conserva el sessionId (no invalida la caché)', async () => {
    loginMock.mockResolvedValue({
      accessToken: 'jwt',
      expiresIn: 900,
      passwordChangeRequired: false,
    });
    await useAuthStore.getState().login('ana@acme.test', 'S3gura!2026');
    const before = useAuthStore.getState().sessionId;

    refreshMock.mockResolvedValue({
      accessToken: 'jwt-rotado',
      expiresIn: 900,
      passwordChangeRequired: false,
    });
    await useAuthStore.getState().refresh();

    expect(useAuthStore.getState().accessToken).toBe('jwt-rotado');
    expect(useAuthStore.getState().sessionId).toBe(before);
  });

  it('clearSession y expireSession anulan el sessionId', () => {
    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated', sessionId: 'prev' });
    useAuthStore.getState().clearSession();
    expect(useAuthStore.getState().sessionId).toBeNull();

    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated', sessionId: 'prev' });
    useAuthStore.getState().expireSession();
    expect(useAuthStore.getState().sessionId).toBeNull();
  });
});
