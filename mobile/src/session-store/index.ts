/**
 * session-store — ÚNICA puerta de acceso a la sesión en la app móvil (AGENTS.md §5).
 *
 * Regla dura: ningún otro módulo puede importar `expo-secure-store`, AsyncStorage ni
 * cualquier otro mecanismo de persistencia de credenciales. Todo consumo de sesión
 * (token access, refresh, tenant, usuario) pasa por esta interfaz.
 *
 * Gate automatizado (MOB-S10, auditoría OWASP 10.2): `eslint.config.js` impone
 * `no-restricted-imports` + `no-restricted-syntax` (require/dynamic import) sobre
 * todo el proyecto, con excepción SOLO para `src/session-store/**`. La prueba
 * negativa `__tests__/session-store-lint.test.ts` (corre con `npm test`) ejecuta
 * ESLint sobre probes virtuales y falla si el gate se relaja. NO desactives
 * esas reglas con eslint-disable sin aprobación del orquestador.
 *
 * Política pendiente — deep links (spec 002): `app.json` declara
 * `scheme: "fixedfy"`. Antes de aceptar cualquier acción originada en una URL
 * entrante (expo-linking / expo-router), la spec 002 debe validarla: allowlist
 * de rutas, sin tokens ni PII en la URL, y nunca hidratar/alterar esta sesión
 * desde un deep link sin verificación contra el backend (la biometría/local no
 * sustituye la autorización del servidor). No cambiar el `scheme` sin decisión
 * del orquestador; la validación de URLs entrantes entra con esa spec.
 *
 * Estado en spec 001 (T8.2): implementación EN MEMORIA, solo para dev/test/scaffold.
 * ⚠️ NO es segura para producción: nada se persiste entre reinicios y el estado vive
 * en el heap del JS runtime.
 *
 * Plan: `expo-secure-store` (Keychain en iOS / Keystore en Android) se cablea como
 * implementación real en la spec 002 (Auth: JWT access 15m + refresh rotativo).
 * Ese cambio debe poder hacerse aquí sin tocar consumidores (DIP).
 *
 * Nunca loguear los valores de sesión (baseline OWASP: sin tokens en logs).
 */

/** Datos de sesión que maneja la app. En 001 solo placeholders tipados. */
export interface SessionData {
  accessToken: string;
  refreshToken: string;
  tenantId: string;
  userId: string;
}

export interface SessionStore {
  get(): Promise<SessionData | null>;
  set(session: SessionData): Promise<void>;
  clear(): Promise<void>;
}

/**
 * Implementación en memoria (dev/test). Ver comentario del módulo: la
 * persistente y segura (SecureStore) entra en spec 002 dentro de este mismo
 * módulo; los consumidores no cambian.
 */
class InMemorySessionStore implements SessionStore {
  #session: SessionData | null = null;

  async get(): Promise<SessionData | null> {
    return this.#session === null ? null : { ...this.#session };
  }

  async set(session: SessionData): Promise<void> {
    this.#session = { ...session };
  }

  async clear(): Promise<void> {
    this.#session = null;
  }
}

/** Instancia única de la app (singleton intencional: una sesión por proceso). */
export const sessionStore: SessionStore = new InMemorySessionStore();

/** Solo para tests: crear stores aislados. */
export function createInMemorySessionStore(): SessionStore {
  return new InMemorySessionStore();
}
