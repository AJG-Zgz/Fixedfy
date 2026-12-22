/**
 * Caché-observable de consultas del feature (spec 006 §7). Semántica de React
 * Query (keys + TTL + invalidación por prefijo + dedup de cargas) SIN
 * dependencias nuevas: el plan 006 §6 declara «Ninguna dependencia nueva» y
 * AGENTS.md §9 exige pasar por plan para añadir librerías; 013 (offline-first,
 * TanStack Query persist + SQLite) lo reemplazará. Es además el "external
 * store" canónico de React: las pantallas se suscriben con
 * `useSyncExternalStore` (lint react-hooks de expo-config: nada de setState en
 * efecto ni refs en render — toda mutación de datos vive aquí).
 *
 * Keys exigidas por la tarea T6 (`query-keys.ts`):
 * - lista:     `['incidents', sessionId, page, pageSize]`
 * - detalle:   `['incident', sessionId, id]`
 * - taxonomía: `['categories', sessionId]` / `['priorities', sessionId]`
 *
 * Aislamiento (AGENTS.md §15): `sessionId` en TODA key y purga por sesión en
 * el provider. Las entradas viejas de otra sesión son inalcanzables por key,
 * y `resetForNewSession()` las borra además de memoria.
 */
import { TicketingApiError, toTicketingError } from './ticketing-errors';

export type QueryKeyPart = string | number | null;
export type QueryKey = readonly QueryKeyPart[];

/**
 * Separador no imprimible (U+001F): ninguna key real (uuid/enteros/literals)
 * lo contiene. Se escribe como escape para no incrustar el carácter de control
 * crudo en el fuente.
 */
const KEY_SEPARATOR = '\u001f';

/**
 * Cada parte se marca por tipo (`s:` string, `n:` número, `-` null) para que
 * `'1'` (string) y `1` (número) o `null` y `'null'` no colisionen al aplanar.
 */
export function serializeQueryKey(key: QueryKey): string {
  return key
    .map((part) => {
      if (part === null) {
        return '-';
      }
      if (typeof part === 'number') {
        return `n:${part}`;
      }
      return `s:${part}`;
    })
    .join(KEY_SEPARATOR);
}

export type QueryEntryStatus = 'idle' | 'loading' | 'success' | 'error';

/**
 * Snapshot inmutable por key (objeto estable entre renders: la semántica de
 * `useSyncExternalStore` exige identidad estable mientras no cambie).
 * `data` se conserva también en `loading`/`error` tras un refill del MISMO
 * key (pull-to-refresh sin parpadeo); un key nuevo arranca en `idle`.
 */
export interface QueryEntrySnapshot<T> {
  readonly status: QueryEntryStatus;
  readonly data: T | null;
  readonly error: TicketingApiError | null;
  readonly storedAt: number;
}

const ABSENT: QueryEntrySnapshot<unknown> = Object.freeze({
  status: 'idle' as const,
  data: null,
  error: null,
  storedAt: 0,
});

const UNSET = Symbol('unset-session');

/** Snapshot compartido para keys ausentes (identidad estable para React). */
export const IDLE_SNAPSHOT: QueryEntrySnapshot<unknown> = ABSENT;

/** Ventana de frescura corta (online-only, D4): remount barato sin tráfico. */
export const TICKETING_STALE_TIME_MS = 15_000;

export interface FetchOptions {
  /** Fuerza la red aunque la entrada esté fresca (pull-to-refresh). */
  readonly force?: boolean;
  /** Reloj inyectable para tests (por defecto `Date.now`). */
  readonly now?: () => number;
}

interface InternalEntry {
  snapshot: QueryEntrySnapshot<unknown>;
  /** Generación: escribe solo la carga vigente tras invalidaciones. */
  generation: number;
}

export class TicketingQueryCache {
  readonly #entries = new Map<string, InternalEntry>();
  readonly #listeners = new Map<string, Set<() => void>>();

  /**
   * Sesión conocida por el store. Centinela: distinguimos «nunca observado»
   * (`UNSET`) de la sesión anónima (`null` = cerrado de sesión, que SÍ purga).
   */
  #sessionTag: string | null | typeof UNSET = UNSET;

  /**
   * Sincroniza la caché con la sesión vigente. Idempotente y seguro de llamar
   * en render: si la tag no cambia es no-op; al cambiar (login, logout,
   * expiración, cambio de usuario) purga TODO y anula cargas en vuelo (§15:
   * los datos de una sesión anterior no se releen). Se llama en render — no
   * en un efecto — porque los efectos de los hijos corren ANTES que los del
   * provider y una purga tardía invalidaría las cargas recién iniciadas.
   *
   * Devuelve `true` SOLO cuando hubo transición real (purga). MOB-001 (spec
   * 017): el provider lo usa para extender la misma garantía a los ficheros de
   * adjuntos en `Paths.cache`, que no viven en memoria y por tanto esta caché
   * no puede borrar.
   */
  syncSession(sessionId: string | null): boolean {
    if (this.#sessionTag !== UNSET && this.#sessionTag !== sessionId) {
      this.resetForNewSession();
      return true;
    }
    this.#sessionTag = sessionId;
    return false;
  }

  get size(): number {
    return this.#entries.size;
  }

  snapshot<T>(key: QueryKey): QueryEntrySnapshot<T> {
    const entry = this.#entries.get(serializeQueryKey(key));
    return entry === undefined
      ? (ABSENT as QueryEntrySnapshot<T>)
      : (entry.snapshot as QueryEntrySnapshot<T>);
  }

  /** True si hay datos de éxito dentro de la ventana de frescura. */
  isFresh(key: QueryKey, now: number, staleTimeMs = TICKETING_STALE_TIME_MS): boolean {
    const entry = this.#entries.get(serializeQueryKey(key));
    return (
      entry !== undefined &&
      entry.snapshot.status === 'success' &&
      now - entry.snapshot.storedAt <= staleTimeMs
    );
  }

  subscribe(key: QueryKey, listener: () => void): () => void {
    const serialized = serializeQueryKey(key);
    const set = this.#listeners.get(serialized) ?? new Set<() => void>();
    set.add(listener);
    this.#listeners.set(serialized, set);
    return () => {
      set.delete(listener);
      if (set.size === 0) {
        this.#listeners.delete(serialized);
      }
    };
  }

  /**
   * Inicia la carga del key si hace falta: dedup (un `loading` por key), TTL
   * (salvo `force`) y cancelación lógica por generación — una invalidación
   * durante el vuelo descarta el resultado sin notificar obsoletos.
   */
  fetch<T>(key: QueryKey, loader: () => Promise<T>, options: FetchOptions = {}): boolean {
    const serialized = serializeQueryKey(key);
    const now = options.now ?? Date.now;
    const current = this.#entries.get(serialized);
    if (current !== undefined) {
      if (current.snapshot.status === 'loading') {
        return false;
      }
      if (
        options.force !== true &&
        current.snapshot.status === 'success' &&
        now() - current.snapshot.storedAt <= TICKETING_STALE_TIME_MS
      ) {
        return false;
      }
    }
    const entry: InternalEntry = {
      generation: (current?.generation ?? 0) + 1,
      snapshot: {
        status: 'loading',
        data: current?.snapshot.data ?? null,
        error: null,
        storedAt: current?.snapshot.storedAt ?? 0,
      },
    };
    this.#entries.set(serialized, entry);
    this.#notify(serialized);

    const { generation } = entry;
    void loader().then(
      (data) => {
        // Solo escribe la carga vigente: si el key fue invalidado o recargado
        // mientras volaba la petición, este resultado es histórico.
        if (entry.generation !== generation) {
          return;
        }
        entry.snapshot = { status: 'success', data, error: null, storedAt: now() };
        this.#notify(serialized);
      },
      (cause: unknown) => {
        if (entry.generation !== generation) {
          return;
        }
        entry.snapshot = {
          status: 'error',
          data: null,
          error: toTicketingError(cause),
          storedAt: 0,
        };
        this.#notify(serialized);
      },
    );
    return true;
  }

  /**
   * Reintento/pull-to-refresh SIN borrar los datos en pantalla:
   * - `success` → marca caducada (el hook vuelve a la red conservando `data`;
   *   `loading` pinta la lista anterior + spinner, patrón keepPreviousData web);
   * - `error`/`idle` → reencola (vuelve a `idle` y el hook relanza);
   * - `loading` → no-op (dedup: una carga por key).
   */
  refetch(key: QueryKey): void {
    const serialized = serializeQueryKey(key);
    const entry = this.#entries.get(serialized);
    if (entry === undefined) {
      return;
    }
    if (entry.snapshot.status === 'success') {
      entry.snapshot = { ...entry.snapshot, storedAt: 0 };
      this.#notify(serialized);
      return;
    }
    if (entry.snapshot.status === 'loading') {
      return;
    }
    entry.generation += 1;
    this.#entries.delete(serialized);
    this.#notify(serialized);
  }

  /** Escritura directa (siembra del 201 en el key de detalle). */
  setData<T>(key: QueryKey, data: T, now: number = Date.now()): void {
    const serialized = serializeQueryKey(key);
    const previous = this.#entries.get(serialized);
    const entry: InternalEntry = {
      generation: (previous?.generation ?? 0) + 1,
      snapshot: { status: 'success', data, error: null, storedAt: now },
    };
    this.#entries.set(serialized, entry);
    this.#notify(serialized);
  }

  /**
   * Invalida la entrada exacta y todas las hijas (`prefix` + separador + …):
   * tras crear se barre `['incidents', sessionId]` completo — cualquier página
   * del board compartido (D3) queda para recarga sin tocar otras sesiones.
   * Devuelve el número de entradas eliminadas.
   */
  invalidatePrefix(prefix: QueryKey): number {
    const needle = serializeQueryKey(prefix);
    let removed = 0;
    for (const serialized of [...this.#entries.keys()]) {
      if (serialized === needle || serialized.startsWith(`${needle}${KEY_SEPARATOR}`)) {
        const entry = this.#entries.get(serialized);
        if (entry !== undefined) {
          entry.generation += 1; // descarta cargas en vuelo de esa entrada
        }
        this.#entries.delete(serialized);
        removed += 1;
        this.#notify(serialized);
      }
    }
    return removed;
  }

  /** Purga total (cierre/expiración de sesión o cambio de usuario). */
  resetForNewSession(): number {
    const serializedKeys = [...this.#entries.keys()];
    const removed = serializedKeys.length;
    for (const serialized of serializedKeys) {
      const entry = this.#entries.get(serialized);
      if (entry !== undefined) {
        entry.generation += 1;
      }
      this.#entries.delete(serialized);
      this.#notify(serialized);
    }
    return removed;
  }

  #notify(serialized: string): void {
    const listeners = this.#listeners.get(serialized);
    if (listeners === undefined) {
      return;
    }
    for (const listener of [...listeners]) {
      listener();
    }
  }
}
