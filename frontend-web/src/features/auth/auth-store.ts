import { create } from 'zustand';
import { authApi } from './api/auth-api';
import { setAuthSessionBridge } from './auth-session';
import { notifySessionExpired } from './session-events';

export type AuthStatus = 'anonymous' | 'authenticating' | 'authenticated';

export interface AuthState {
  /** JWT de acceso. Solo en memoria: no se persiste en localStorage/sessionStorage. */
  readonly accessToken: string | null;
  readonly status: AuthStatus;
  login: (email: string, password: string) => Promise<void>;
  logout: (allDevices?: boolean) => Promise<void>;
  /** Devuelve el nuevo token o `null`; nunca lanza (lo usa el refresh silencioso). */
  refresh: () => Promise<string | null>;
  clearSession: () => void;
  /** Limpia + notifica al router para redirigir a `/login`. */
  expireSession: () => void;
}

export const useAuthStore = create<AuthState>()((set, get) => ({
  accessToken: null,
  status: 'anonymous',

  login: async (email, password) => {
    set({ status: 'authenticating' });
    try {
      const tokens = await authApi.login({ email, password });
      set({ accessToken: tokens.accessToken, status: 'authenticated' });
    } catch (cause) {
      set({ accessToken: null, status: 'anonymous' });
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
    set({ accessToken: null, status: 'anonymous' });
  },

  refresh: async () => {
    set({ status: 'authenticating' });
    try {
      const tokens = await authApi.refresh();
      set({ accessToken: tokens.accessToken, status: 'authenticated' });
      return tokens.accessToken;
    } catch {
      // Arranque sin cookie / refresh caducado: anónimo sin romper la app.
      set({ accessToken: null, status: 'anonymous' });
      return null;
    }
  },

  clearSession: () => {
    set({ accessToken: null, status: 'anonymous' });
  },

  expireSession: () => {
    set({ accessToken: null, status: 'anonymous' });
    notifySessionExpired();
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
});
