import { create } from 'zustand';
import {
  authApi,
  type AuthTokens,
  type LoginResult,
  type TwoFactorChallenge,
} from './api/auth-api';
import { AuthApiError } from './api/auth-errors';
import { setAuthSessionBridge } from './auth-session';
import {
  notifyPasswordChangeRequired,
  notifySessionEnded,
  notifySessionExpired,
  notifyTwoFactorRequired,
} from './session-events';

export type AuthStatus = 'anonymous' | 'authenticating' | 'authenticated';

/**
 * Identificador de sesión cliente (WB-01/BK-04): se genera al iniciar una sesión
 * nueva (login o refresh de arranque) y se anula al cerrarla. NO es un secreto ni
 * sustituye al JWT: solo sirve para que las query keys de datos de servidor (p.
 * ej. `['users', sessionId, filters]`) no puedan rehidrarse entre usuarios. Es
 * efímero y vive únicamente en memoria.
 */
/** Vista defensiva de Web Crypto: en algunos entornos (SSR/tests) puede faltar. */
interface RandomSource {
  readonly randomUUID?: () => string;
  readonly getRandomValues?: (array: Uint8Array) => Uint8Array;
}

function createSessionId(): string {
  const source = globalThis.crypto as unknown as RandomSource | undefined;
  if (typeof source?.randomUUID === 'function') {
    return source.randomUUID();
  }
  if (typeof source?.getRandomValues === 'function') {
    const bytes = new Uint8Array(16);
    source.getRandomValues(bytes);
    return [...bytes].map((byte) => byte.toString(16).padStart(2, '0')).join('');
  }
  // Fallback determinista solo para entornos sin Web Crypto (nunca en la app).
  return `s-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
}

export interface AuthState {
  /** JWT de acceso. Solo en memoria: no se persiste en localStorage/sessionStorage. */
  readonly accessToken: string | null;
  readonly status: AuthStatus;
  /**
   * Identidad efímera de la sesión actual (ver `createSessionId`). `null` cuando
   * no hay sesión; cambia en cada login/arranque autenticado, pero NO en los
   * refresh silenciosos intra-sesión (mismo usuario → mismas query keys válidas).
   */
  readonly sessionId: string | null;
  /**
   * Gate H6/US-6 (spec 003): `true` mientras el usuario deba cambiar su
   * contraseña. Lo fijan login/refresh (`password-change-required`) y la
   * detección transversal del middleware ante un `403 PasswordChangeRequired`;
   * lo libera `completePasswordChange` tras el `204`.
   */
  readonly passwordChangeRequired: boolean;
  /**
   * Gate US-3 (spec 004): `true` mientras un TenantAdmin activo sin 2FA queda
   * bloqueado por el backend (`403 TwoFactorRequired` en cualquier endpoint no
   * exento). Lo fijan la detección transversal del middleware y el snapshot de
   * login con desafío; lo libera `completeTwoFactorSetup` tras activar.
   */
  readonly twoFactorRequired: boolean;
  /**
   * US-1/US-5 (spec 004): último estado 2FA OBSERVADO por esta pestaña
   * (activación, desactivación, desafío de login superado o `409
   * TwoFactorAlreadyEnabled`). SOLO memoria: no es autoridad (la autoridad es la
   * BD por petición) y sin endpoints de estado en el contrato MVP, la página de
   * seguridad lo revalida por sondeo (setup → 409).
   */
  readonly twoFactorEnabled: boolean;
  /**
   * US-2 (spec 004): desafío pendiente del login en dos pasos. El token opaco
   * vive SOLO en memoria mientras dura el flujo (nunca Web Storage); un login
   * nuevo lo sustituye y cerrar sesión lo descarta.
   */
  readonly twoFactorChallenge: (TwoFactorChallenge & { readonly expiresAt: number }) | null;
  login: (email: string, password: string) => Promise<void>;
  /**
   * Canjea el desafío por la sesión completa (`POST auth/2fa/verify`). Lanza el
   * `AuthApiError` normalizado (401 uniforme, 403 Locked, 429) para la UI del
   * challenge; en éxito abre sesión igual que un login sin 2FA.
   */
  verifyTwoFactorLogin: (code: string) => Promise<void>;
  /** Descarta el desafío sin cerrar nada (el usuario vuelve a `/login`). */
  cancelTwoFactorChallenge: () => void;
  logout: (allDevices?: boolean) => Promise<void>;
  /** Devuelve el nuevo token o `null`; nunca lanza (lo usa el refresh silencioso). */
  refresh: () => Promise<string | null>;
  clearSession: () => void;
  /** Limpia + notifica al router para redirigir a `/login`. */
  expireSession: () => void;
  /** El middleware detectó `403 PasswordChangeRequired` en cualquier petición. */
  markPasswordChangeRequired: () => void;
  /** `POST me/change-password` devolvió 204: el gate queda liberado. */
  completePasswordChange: () => void;
  /** El middleware detectó `403 TwoFactorRequired` (gate 2FA, spec 004 US-3). */
  markTwoFactorRequired: () => void;
  /** `POST me/2fa/activate` devolvió 200: el gate 2FA queda liberado. */
  completeTwoFactorSetup: () => void;
  /** Registrar el estado 2FA observado (409 AlreadyEnabled, desactivación…). */
  setTwoFactorEnabled: (enabled: boolean) => void;
}

const INITIAL_ANONYMOUS = {
  accessToken: null,
  status: 'anonymous',
  sessionId: null,
  passwordChangeRequired: false,
  twoFactorRequired: false,
  twoFactorEnabled: false,
  twoFactorChallenge: null,
} as const;

export const useAuthStore = create<AuthState>()((set, get) => ({
  accessToken: null,
  status: 'anonymous',
  sessionId: null,
  passwordChangeRequired: false,
  twoFactorRequired: false,
  twoFactorEnabled: false,
  twoFactorChallenge: null,

  login: async (email, password) => {
    set({ status: 'authenticating' });
    try {
      const result: LoginResult = await authApi.login({ email, password });
      if (result.kind === 'two-factor-challenge') {
        // US-2 (spec 004): credenciales válidas pero SIN sesión todavía: se
        // guarda el desafío en memoria (nunca Web Storage) y la página navega a
        // `/login/2fa`. Un login nuevo reemplaza el anterior (máx. 1 activo).
        set({
          ...INITIAL_ANONYMOUS,
          twoFactorChallenge: {
            ...result.challenge,
            expiresAt: Date.now() + result.challenge.expiresIn * 1000,
          },
          twoFactorEnabled: true,
        });
        return;
      }
      set({
        accessToken: result.tokens.accessToken,
        status: 'authenticated',
        // Sesión nueva → identidad nueva: las keys de datos de A no sirven para B.
        sessionId: createSessionId(),
        passwordChangeRequired: result.tokens.passwordChangeRequired,
        twoFactorRequired: false,
        twoFactorChallenge: null,
      });
    } catch (cause) {
      set({ ...INITIAL_ANONYMOUS });
      throw cause;
    }
  },

  verifyTwoFactorLogin: async (code) => {
    const challenge = get().twoFactorChallenge;
    if (challenge === null) {
      // Sin desafío en memoria (recarga, login caducado…): el flujo se rehace
      // desde `/login`; nunca se reintenta con un token fantasma.
      throw new AuthApiError({ code: 'TwoFactorTokenInvalid', status: 401 });
    }
    // El desafío NO se descarta a ciegas ante fallos: 400 (código malo) permite
    // reintentar; 401/403 lo dejan inservible en BD, pero la pantalla ofrece
    // explícitamente «volver a iniciar sesión» (cancelTwoFactorChallenge).
    const tokens: AuthTokens = await authApi.verifyTwoFactor(challenge.twoFactorToken, code);
    set({
      accessToken: tokens.accessToken,
      status: 'authenticated',
      sessionId: createSessionId(),
      passwordChangeRequired: tokens.passwordChangeRequired,
      twoFactorRequired: false,
      // El desafío se consume con la sesión (un solo propósito, H-05).
      twoFactorChallenge: null,
      twoFactorEnabled: true,
    });
  },

  cancelTwoFactorChallenge: () => {
    set({ twoFactorChallenge: null });
  },

  logout: async (allDevices = false) => {
    const hadToken = get().accessToken !== null;
    try {
      if (hadToken) {
        await authApi.logout(allDevices);
      }
    } catch {
      // El fallo remoto no puede impedir el cierre de sesión local.
    }
    set({ ...INITIAL_ANONYMOUS });
    // WB-01/BK-04: avisa (AuthProvider) para purgar el caché de React Query; el
    // store de por sí no conoce el QueryClient (vive fuera del árbol React).
    notifySessionEnded();
  },

  refresh: async () => {
    set({ status: 'authenticating' });
    try {
      const tokens = await authApi.refresh();
      // Refresh silencioso intra-sesión: conserva la identidad si ya existía
      // (mismo usuario, misma caché válida); la arranca si venimos de anónimo
      // (bootstrap tras recarga). Nunca rota en cada rotación de token.
      const sessionId = get().sessionId ?? createSessionId();
      set({
        accessToken: tokens.accessToken,
        status: 'authenticated',
        sessionId,
        passwordChangeRequired: tokens.passwordChangeRequired,
        twoFactorChallenge: null,
      });
      return tokens.accessToken;
    } catch {
      // Arranque sin cookie / refresh caducado: anónimo sin romper la app.
      // Se conserva `twoFactorChallenge`: el bootstrap puede correr CON un
      // desafío de login pendiente en memoria (no hay sesión que pisar).
      set({
        accessToken: null,
        status: 'anonymous',
        sessionId: null,
        passwordChangeRequired: false,
        twoFactorRequired: false,
      });
      return null;
    }
  },

  clearSession: () => {
    set({ ...INITIAL_ANONYMOUS });
  },

  expireSession: () => {
    set({ ...INITIAL_ANONYMOUS });
    // La expiración navega a /login (session-expired) y purga el caché en el
    // listener de AuthProvider, que ya cubre el fin de sesión: no se emite
    // `session-ended` aquí para no purgar dos veces.
    notifySessionExpired();
  },

  markPasswordChangeRequired: () => {
    set({ passwordChangeRequired: true });
  },

  completePasswordChange: () => {
    set({ passwordChangeRequired: false });
  },

  markTwoFactorRequired: () => {
    // El snapshot de BD del backend afirma `TwoFactorEnabled=false` al emitir el
    // 403: el estado observado se alinea con la autoridad.
    set({ twoFactorRequired: true, twoFactorEnabled: false });
  },

  completeTwoFactorSetup: () => {
    set({ twoFactorRequired: false, twoFactorEnabled: true });
  },

  setTwoFactorEnabled: (enabled) => {
    set({
      twoFactorEnabled: enabled,
      // Queda coherente con el gate: activar lo libera; desactivar no lo abre
      // (solo el 403 del backend, que es la autoridad, puede abrirlo).
      twoFactorRequired: enabled ? false : get().twoFactorRequired,
    });
  },
}));

// El middleware lee el token y refresca a través de este puente, sin importar
// el store (evita el ciclo store → auth-api → api-client → store).
setAuthSessionBridge({
  getAccessToken: () => useAuthStore.getState().accessToken,
  refresh: () => useAuthStore.getState().refresh(),
  onSessionExpired: () => {
    useAuthStore.getState().expireSession();
  },
  onPasswordChangeRequired: () => {
    // El flag live en el store; la NAVEGACIÓN la decide AuthProvider vía el
    // evento (el middleware sigue sin conocer el router).
    useAuthStore.getState().markPasswordChangeRequired();
    notifyPasswordChangeRequired();
  },
  onTwoFactorRequired: () => {
    // Espejo del gate de contraseña (spec 004 US-3): flag en el store y
    // navegación decidida por AuthProvider (→ `/settings/security`).
    useAuthStore.getState().markTwoFactorRequired();
    notifyTwoFactorRequired();
  },
});
