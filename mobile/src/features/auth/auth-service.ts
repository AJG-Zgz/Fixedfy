import { registerAuthSession } from '@/api-client/session-bridge';
import {
  registerSessionRefresher,
  sessionStore,
  type SessionData,
} from '@/session-store';

import { authApi, type LoginCredentials } from './auth-api';
import { decodeAccessTokenClaims } from './decode-access-token';
import { notifySessionExpired } from './session-events';

/**
 * Composición de la sesión móvil (spec 002): aquí se cablean el session-store,
 * el api-client y los eventos de expiración. Este módulo es el único que puede
 * importar ambos lados, rompiendo el ciclo de imports.
 */

let currentAccessToken: string | null = null;

function toSession(accessToken: string): SessionData {
  const claims = decodeAccessTokenClaims(accessToken);
  return { accessToken, tenantId: claims.tenantId, userId: claims.userId };
}

/** Login email/password; propaga `AuthApiError` para que la UI traduzca el código. */
export async function signIn(credentials: LoginCredentials): Promise<void> {
  const tokens = await authApi.login(credentials);
  await sessionStore.set(toSession(tokens.accessToken));
  currentAccessToken = tokens.accessToken;
}

/**
 * Cierre de sesión: el fallo remoto nunca impide limpiar el estado local.
 * No notifica "sesión expirada" porque el cierre es intencionado.
 */
export async function signOut(allDevices = false): Promise<void> {
  try {
    if (currentAccessToken !== null) {
      await authApi.logout(allDevices);
    }
  } catch {
    // best-effort: logout global/local no puede bloquear el cierre local
  }
  currentAccessToken = null;
  await sessionStore.clear();
}

/**
 * Refresh silencioso de arranque: intenta rotar la cookie httpOnly. Devuelve
 * `true` si hay sesión recuperada. Nunca lanza.
 */
export async function bootstrapSession(): Promise<boolean> {
  if (currentAccessToken !== null) {
    return true;
  }
  const token = await sessionStore.refresh();
  currentAccessToken = token;
  return token !== null;
}

/** Token vigente en memoria (lo lee el puente del api-client de forma síncrona). */
export function getAccessToken(): string | null {
  return currentAccessToken;
}

// ── Cableado (una vez por proceso) ─────────────────────────────────────────
// El store refresca a través de la API generada, sin importar api-client.
registerSessionRefresher(async () => {
  try {
    const tokens = await authApi.refresh();
    await sessionStore.set(toSession(tokens.accessToken));
    currentAccessToken = tokens.accessToken;
    return tokens.accessToken;
  } catch {
    return null;
  }
});

// El api-client adjunta el token y, ante 401, refresca por este puente.
registerAuthSession({
  getAccessToken: () => currentAccessToken,
  refresh: async () => {
    const token = await sessionStore.refresh();
    currentAccessToken = token;
    return token;
  },
  onSessionExpired: () => {
    currentAccessToken = null;
    void sessionStore.clear();
    notifySessionExpired();
  },
});
