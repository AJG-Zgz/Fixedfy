/**
 * Contratos del session-store (spec 002, tarea 6.2).
 *
 * `accessToken` es el ÚNICO secreto que se persiste, y solo mediante
 * `expo-secure-store` (Keychain iOS / Keystore Android). El refresh token NUNCA
 * se guarda en JS: viaja en la cookie httpOnly que gestiona el cliente HTTP con
 * `credentials: 'include'` (design.md §9).
 */

/** Datos de sesión que maneja la app. */
export interface SessionData {
  accessToken: string;
  /**
   * `tenant_id` del claim del access token (nunca lo aporta el cliente). Puede
   * ser `null` mientras el token no se haya decodificado (p. ej. tras reinicio,
   * antes del refresh silencioso).
   */
  tenantId: string | null;
  /** `sub` del access token. Mismo criterio que `tenantId`. */
  userId: string | null;
}

/**
 * Adaptador mínimo sobre el almacenamiento seguro. Se inyecta en
 * `SecureSessionStore` para poder probar sin el módulo nativo de Keychain.
 */
export interface SecureStorageAdapter {
  getItemAsync(key: string): Promise<string | null>;
  setItemAsync(key: string, value: string): Promise<void>;
  deleteItemAsync(key: string): Promise<void>;
}

/**
 * Refresco registrado por la capa de composición (`src/features/auth`). Así el
 * store no importa el api-client (evita el ciclo
 * `session-store → api-client → session-store`).
 */
export type SessionRefresher = () => Promise<string | null>;

export interface SessionStore {
  get(): Promise<SessionData | null>;
  set(session: SessionData): Promise<void>;
  clear(): Promise<void>;
  getAccessToken(): Promise<string | null>;
  setAccessToken(token: string): Promise<void>;
  /**
   * Rota el refresh con la cookie httpOnly y devuelve el nuevo access token.
   * Nunca lanza: `null` = sin cookie / refresh inválido / error de red.
   */
  refresh(): Promise<string | null>;
}
