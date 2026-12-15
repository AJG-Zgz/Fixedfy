/**
 * Puente entre la capa HTTP (fetch del api-client) y el store de sesión.
 *
 * Existe para romper el ciclo de imports store → auth-api → api-client → store:
 * el middleware solo conoce esta interfaz y el store la registra al cargarse.
 * El access token nunca se persiste; `getAccessToken` lee la copia en memoria.
 */
export interface AuthSessionBridge {
  getAccessToken(): string | null;
  refresh(): Promise<string | null>;
  onSessionExpired(): void;
  /** El middleware detectó un `403 PasswordChangeRequired` (gate H6/US-6). */
  onPasswordChangeRequired(): void;
  /** El middleware detectó un `403 TwoFactorRequired` (spec 004 US-3, gate 2FA). */
  onTwoFactorRequired(): void;
}

let currentBridge: AuthSessionBridge | null = null;

export function setAuthSessionBridge(bridge: AuthSessionBridge): void {
  currentBridge = bridge;
}

export function getAuthSession(): AuthSessionBridge | null {
  return currentBridge;
}
