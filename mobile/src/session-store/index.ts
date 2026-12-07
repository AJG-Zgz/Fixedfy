/**
 * session-store — ÚNICA puerta de acceso a la sesión en la app móvil (AGENTS.md §5).
 *
 * Regla dura: ningún otro módulo puede importar `expo-secure-store`, AsyncStorage ni
 * cualquier otro mecanismo de persistencia de credenciales. Todo consumo de sesión
 * (token access, tenant, usuario) pasa por esta interfaz.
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
 * Estado en spec 002 (T6.2): implementación de producción con
 * `expo-secure-store` (Keychain iOS / Keystore Android). Solo se persiste el
 * `accessToken`; el refresh token vive exclusivamente en la cookie httpOnly que
 * gestiona el cliente HTTP (`credentials: 'include'`), por lo que aquí NO hay
 * `refreshToken` en el contrato.
 *
 * El `refresh()` delega en un refresher registrado por
 * `src/features/auth` (`registerSessionRefresher`) para no crear el ciclo
 * `session-store → api-client → session-store`.
 *
 * Nunca loguear los valores de sesión (baseline OWASP: sin tokens en logs).
 */

import { nativeSecureStorage } from './secure-storage';
import type {
  SecureStorageAdapter,
  SessionData,
  SessionRefresher,
  SessionStore,
} from './types';

export type {
  SecureStorageAdapter,
  SessionData,
  SessionRefresher,
  SessionStore,
} from './types';

/** Namespace de app para no colisionar con otras apps del dispositivo. */
export const SESSION_STORAGE_KEY = 'fixedfy.session.access-token';

let registeredRefresher: SessionRefresher | null = null;

/**
 * Registra el refresher real (compuesto en `src/features/auth`). Pasar `null`
 * lo desregistra (tests).
 */
export function registerSessionRefresher(refresher: SessionRefresher | null): void {
  registeredRefresher = refresher;
}

/** Solo para tests: deja el registro de refresco vacío. */
export function resetSessionRefresher(): void {
  registeredRefresher = null;
}

export interface SecureSessionStoreOptions {
  /** Almacenamiento seguro; inyectable para tests (nunca Keychain real en Jest). */
  storage: SecureStorageAdapter;
  /** Clave de Keychain/Keystore (namespace de app por defecto). */
  key?: string;
  /** Refresher explícito; si se omite se usa el registrado globalmente. */
  refresher?: SessionRefresher;
}

/**
 * Implementación de producción: cachea la sesión en memoria para no golpear el
 * Keychain en cada petición y persiste únicamente el access token.
 */
export class SecureSessionStore implements SessionStore {
  readonly #storage: SecureStorageAdapter;
  readonly #key: string;
  readonly #refresher: SessionRefresher | null;
  #session: SessionData | null = null;
  #loaded = false;
  #refreshInFlight: Promise<string | null> | null = null;

  constructor({ storage, key = SESSION_STORAGE_KEY, refresher }: SecureSessionStoreOptions) {
    this.#storage = storage;
    this.#key = key;
    this.#refresher = refresher ?? null;
  }

  async get(): Promise<SessionData | null> {
    await this.#hydrate();
    return this.#session === null ? null : { ...this.#session };
  }

  async set(session: SessionData): Promise<void> {
    if (session.accessToken.trim() === '') {
      throw new Error('session-store: accessToken vacío, sesión no persistida');
    }
    // Persistir ANTES de publicar en memoria: si el Keychain falla, no dejamos
    // una sesión "fantasma" que parezca válida.
    await this.#storage.setItemAsync(this.#key, session.accessToken);
    this.#session = { ...session };
    this.#loaded = true;
  }

  async clear(): Promise<void> {
    this.#session = null;
    this.#loaded = true;
    try {
      await this.#storage.deleteItemAsync(this.#key);
    } catch {
      // La sesión ya está limpia en memoria; un fallo del Keychain al borrar no
      // debe impedir el cierre de sesión local.
    }
  }

  async getAccessToken(): Promise<string | null> {
    const session = await this.get();
    return session?.accessToken ?? null;
  }

  async setAccessToken(token: string): Promise<void> {
    const current = await this.get();
    // Conserva tenant/user ya decodificados (el refresh silencioso los repone).
    await this.set({
      accessToken: token,
      tenantId: current?.tenantId ?? null,
      userId: current?.userId ?? null,
    });
  }

  async refresh(): Promise<string | null> {
    const refresher = this.#refresher ?? registeredRefresher;
    if (refresher === null) {
      return null;
    }

    // Single-flight: refresh concurrentes comparten la misma promesa (la cookie
    // rota una sola vez; un segundo POST provocaría `TokenReused`).
    this.#refreshInFlight ??= Promise.resolve()
      .then(() => refresher())
      .then(async (token) => {
        if (token === null || token.trim() === '') {
          await this.clear();
          return null;
        }
        await this.setAccessToken(token);
        return token;
      })
      .catch(async () => {
        await this.clear();
        return null;
      })
      .finally(() => {
        this.#refreshInFlight = null;
      });

    return this.#refreshInFlight;
  }

  async #hydrate(): Promise<void> {
    if (this.#loaded || this.#session !== null) {
      return;
    }
    this.#loaded = true;
    try {
      const token = await this.#storage.getItemAsync(this.#key);
      if (typeof token === 'string' && token !== '') {
        this.#session = { accessToken: token, tenantId: null, userId: null };
      }
    } catch {
      // Keychain no disponible (p. ej. web): sesión anónima, sin romper la app.
      this.#session = null;
    }
  }
}

/** Almacenamiento en memoria; solo dev/test (no persiste entre reinicios). */
export function createMemorySecureStorage(): SecureStorageAdapter {
  const values = new Map<string, string>();
  return {
    async getItemAsync(key) {
      return values.get(key) ?? null;
    },
    async setItemAsync(key, value) {
      values.set(key, value);
    },
    async deleteItemAsync(key) {
      values.delete(key);
    },
  };
}

/** Instancia única de la app (singleton intencional: una sesión por proceso). */
export const sessionStore: SessionStore = new SecureSessionStore({
  storage: nativeSecureStorage,
});

/**
 * Solo para tests: store aislado con almacenamiento en memoria. Mantiene el
 * mismo contrato (`get/set/clear/getAccessToken/setAccessToken/refresh`) que la
 * implementación de producción, sin tocar el Keychain.
 */
export function createInMemorySessionStore(
  options: { refresher?: SessionRefresher } = {},
): SessionStore {
  return new SecureSessionStore({
    storage: createMemorySecureStorage(),
    ...(options.refresher === undefined ? {} : { refresher: options.refresher }),
  });
}
