import { create } from 'zustand';
import { authApi } from './api/auth-api';
import { setAuthSessionBridge } from './auth-session';
import {
  notifyPasswordChangeRequired,
  notifySessionEnded,
  notifySessionExpired,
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
  login: (email: string, password: string) => Promise<void>;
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
}

export const useAuthStore = create<AuthState>()((set, get) => ({
  accessToken: null,
  status: 'anonymous',
  sessionId: null,
  passwordChangeRequired: false,

  login: async (email, password) => {
    set({ status: 'authenticating' });
    try {
      const tokens = await authApi.login({ email, password });
      set({
        accessToken: tokens.accessToken,
        status: 'authenticated',
        // Sesión nueva → identidad nueva: las keys de datos de A no sirven para B.
        sessionId: createSessionId(),
        passwordChangeRequired: tokens.passwordChangeRequired,
      });
    } catch (cause) {
      set({
        accessToken: null,
        status: 'anonymous',
        sessionId: null,
        passwordChangeRequired: false,
      });
      throw cause;
    }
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
    set({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
    });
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
      });
      return tokens.accessToken;
    } catch {
      // Arranque sin cookie / refresh caducado: anónimo sin romper la app.
      set({
        accessToken: null,
        status: 'anonymous',
        sessionId: null,
        passwordChangeRequired: false,
      });
      return null;
    }
  },

  clearSession: () => {
    set({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
    });
  },

  expireSession: () => {
    set({
      accessToken: null,
      status: 'anonymous',
      sessionId: null,
      passwordChangeRequired: false,
    });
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
});
