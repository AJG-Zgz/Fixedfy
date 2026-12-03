/**
 * Puente entre la capa HTTP (`src/api-client`) y la sesión.
 *
 * Vive aquí (módulo sin imports) para romper el ciclo
 * `session-store → api-client → session-store`: el api-client solo conoce esta
 * interfaz y `src/features/auth` la registra al cargarse. El access token nunca
 * se persiste aquí; `getAccessToken` lee la copia en memoria de la composición.
 */
export interface AuthSessionBridge {
  /** Token vigente en memoria, o `null` si no hay sesión. Síncrono a propósito. */
  getAccessToken(): string | null;
  /** Rota el refresh (cookie httpOnly) y devuelve el token nuevo o `null`. */
  refresh(): Promise<string | null>;
  /** Limpia la sesión y notifica la expiración (sin conocer el router). */
  onSessionExpired(): void;
}

let currentBridge: AuthSessionBridge | null = null;

export function registerAuthSession(bridge: AuthSessionBridge | null): void {
  currentBridge = bridge;
}

export function getAuthSession(): AuthSessionBridge | null {
  return currentBridge;
}

/** Solo para tests: aísla el registro entre suites. */
export function resetAuthSession(): void {
  currentBridge = null;
}
