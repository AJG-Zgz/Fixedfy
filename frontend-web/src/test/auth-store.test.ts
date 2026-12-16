import { beforeEach, describe, expect, it, vi } from 'vitest';
import { authApi } from '../features/auth/api/auth-api';
import { AuthApiError } from '../features/auth/api/auth-errors';
import { useAuthStore } from '../features/auth/auth-store';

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
      twoFactorRequired: false,
      twoFactorEnabled: false,
      twoFactorChallenge: null,
    });
    localStorage.clear();
    sessionStorage.clear();
  });

  it('login guarda el access token en memoria y marca authenticated', async () => {
    loginMock.mockResolvedValue({
      kind: 'session',
      tokens: { accessToken: 'jwt-en-memoria', expiresIn: 900, passwordChangeRequired: false },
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
      kind: 'session',
      tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: true },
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
      kind: 'session',
      tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: false },
    });

    await useAuthStore.getState().login('ana@acme.test', 'S3gura!2026');

    expect(useAuthStore.getState().sessionId).toBeTruthy();
  });

  it('logout anula el sessionId y un login posterior genera uno distinto', async () => {
    loginMock.mockResolvedValue({
      kind: 'session',
      tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: false },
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
      kind: 'session',
      tokens: { accessToken: 'jwt', expiresIn: 900, passwordChangeRequired: false },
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

// --- spec 004 (WEB-01): desafío de login 2FA y flags de gate/estado en memoria ---
describe('auth-store — 2FA (spec 004 US-2/US-3)', () => {
  const verifyMock = vi.mocked(authApi.verifyTwoFactor);

  beforeEach(() => {
    loginMock.mockReset();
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

  it('login con desafío deja la sesión anónima y guarda el token SOLO en memoria', async () => {
    loginMock.mockResolvedValue({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-1', expiresIn: 300 },
    });

    await useAuthStore.getState().login('admin@fixedfy.test', 'Admin123!');

    const state = useAuthStore.getState();
    expect(state.status).toBe('anonymous');
    expect(state.accessToken).toBeNull();
    expect(state.twoFactorChallenge?.twoFactorToken).toBe('chal-1');
    expect(state.twoFactorEnabled).toBe(true);
    // Nunca Web Storage (mismo criterio ASVS que el access token).
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });

  it('un login nuevo reemplaza el desafío anterior (máx. 1 activo)', async () => {
    loginMock.mockResolvedValue({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-viejo', expiresIn: 300 },
    });
    await useAuthStore.getState().login('a@b.test', 'x');
    loginMock.mockResolvedValue({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-nuevo', expiresIn: 300 },
    });
    await useAuthStore.getState().login('a@b.test', 'x');

    expect(useAuthStore.getState().twoFactorChallenge?.twoFactorToken).toBe('chal-nuevo');
  });

  it('verifyTwoFactorLogin abre la sesión, consume el desafío y marca 2FA activada', async () => {
    loginMock.mockResolvedValue({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-1', expiresIn: 300 },
    });
    await useAuthStore.getState().login('admin@fixedfy.test', 'Admin123!');
    verifyMock.mockResolvedValue({
      accessToken: 'jwt-2fa',
      expiresIn: 900,
      passwordChangeRequired: false,
    });

    await useAuthStore.getState().verifyTwoFactorLogin('123456');

    expect(verifyMock).toHaveBeenCalledWith('chal-1', '123456');
    const state = useAuthStore.getState();
    expect(state).toMatchObject({
      accessToken: 'jwt-2fa',
      status: 'authenticated',
      twoFactorChallenge: null,
      twoFactorEnabled: true,
      twoFactorRequired: false,
    });
    expect(state.sessionId).toBeTruthy();
  });

  it('verify sin desafío lanza 401 uniforme y no llama al backend', async () => {
    await expect(useAuthStore.getState().verifyTwoFactorLogin('123456')).rejects.toMatchObject({
      code: 'TwoFactorTokenInvalid',
      status: 401,
    });
    expect(verifyMock).not.toHaveBeenCalled();
  });

  it('verify fallido conserva el desafío (400 reintentable; el usuario decide salir)', async () => {
    loginMock.mockResolvedValue({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-1', expiresIn: 300 },
    });
    await useAuthStore.getState().login('a@b.test', 'x');
    verifyMock.mockRejectedValue(new AuthApiError({ code: 'TwoFactorCodeInvalid', status: 400 }));

    await expect(useAuthStore.getState().verifyTwoFactorLogin('000000')).rejects.toMatchObject({
      code: 'TwoFactorCodeInvalid',
    });
    expect(useAuthStore.getState().twoFactorChallenge).not.toBeNull();
    expect(useAuthStore.getState().status).toBe('anonymous');
  });

  it('cancelTwoFactorChallenge descarta el desafío', async () => {
    loginMock.mockResolvedValue({
      kind: 'two-factor-challenge',
      challenge: { twoFactorToken: 'chal-1', expiresIn: 300 },
    });
    await useAuthStore.getState().login('a@b.test', 'x');

    useAuthStore.getState().cancelTwoFactorChallenge();
    expect(useAuthStore.getState().twoFactorChallenge).toBeNull();
  });

  it('markTwoFactorRequired abre el gate y completeTwoFactorSetup lo libera', () => {
    useAuthStore.setState({ accessToken: 'jwt', status: 'authenticated', twoFactorEnabled: true });

    useAuthStore.getState().markTwoFactorRequired();
    expect(useAuthStore.getState()).toMatchObject({
      twoFactorRequired: true,
      twoFactorEnabled: false,
    });

    useAuthStore.getState().completeTwoFactorSetup();
    expect(useAuthStore.getState()).toMatchObject({
      twoFactorRequired: false,
      twoFactorEnabled: true,
    });
  });

  it('logout y expiración reinician desafío y flags 2FA (sin sesión no hay gate)', async () => {
    logoutMock.mockReset();
    logoutMock.mockResolvedValue(undefined);
    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      twoFactorChallenge: { twoFactorToken: 'chal', expiresIn: 300, expiresAt: Date.now() },
      twoFactorRequired: true,
      twoFactorEnabled: true,
    });

    await useAuthStore.getState().logout();
    expect(useAuthStore.getState()).toMatchObject({
      twoFactorChallenge: null,
      twoFactorRequired: false,
      twoFactorEnabled: false,
    });

    useAuthStore.setState({
      accessToken: 'jwt',
      status: 'authenticated',
      twoFactorRequired: true,
      twoFactorEnabled: false,
    });
    useAuthStore.getState().expireSession();
    expect(useAuthStore.getState().twoFactorRequired).toBe(false);
  });
});
