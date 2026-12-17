import { useCallback, useEffect, useMemo, useState, useSyncExternalStore } from 'react';

import {
  ticketingApi,
  type CreateIncidentInput,
  type CreateIncidentResult,
  type IncidentDetail,
  type IncidentsPage,
} from './ticketing-api';
import {
  IDLE_SNAPSHOT,
  type QueryEntrySnapshot,
  type QueryKey,
  TicketingQueryCache,
} from './ticketing-cache';
import { useTicketing } from './ticketing-context';
import { TicketingApiError } from './ticketing-errors';
import {
  categoriesQueryKey,
  incidentQueryKey,
  incidentsListPrefixKey,
  incidentsQueryKey,
  prioritiesQueryKey,
} from './query-keys';
import {
  activeCategoryOptions,
  activePriorityOptions,
  type TaxonomyOption,
} from './taxonomy';

/**
 * Hooks de datos del feature (spec 006 §7 / T6). El store observable es la
 * única fuente mutable: los componentes se suscriben con
 * `useSyncExternalStore` (patrón canónico React para estado externo — el lint
 * react-hooks de `eslint-config-expo` prohíbe refs en render y setState
 * síncrono en efectos), y el efecto solo REVALIDA el sistema externo
 * (`cache.fetch`) cuando el snapshot lo pide. Sin `fetch` suelto: todo pasa
 * por `ticketingApi` (AGENTS.md §5). Ninguna clave guarda PII.
 */

export type TicketingQueryStatus = 'loading' | 'success' | 'error';

export interface TicketingQueryState<T> {
  readonly status: TicketingQueryStatus;
  readonly data: T | null;
  readonly error: TicketingApiError | null;
}

export interface ObservableQuery<T> extends TicketingQueryState<T> {
  readonly refreshing: boolean;
  /** Fuerza la red conservando los datos en pantalla (pull-to-refresh/retry). */
  refetch(): void;
}

/** Errores de sesión no recuperable: el `SessionGate` (002/004) ya redirige. */
function sessionMissingError(): TicketingApiError {
  return new TicketingApiError({ code: 'SessionExpired', status: 401 });
}

/** Estado terminal sin key (sin sesión): nunca se toca la red con él. */
function missingKeyState<T>(error: TicketingApiError): ObservableQuery<T> {
  return { status: 'error', data: null, error, refreshing: false, refetch: () => {} };
}

function deriveStatus(snapshot: QueryEntrySnapshot<unknown>): TicketingQueryStatus {
  if (snapshot.status === 'success') {
    return 'success';
  }
  if (snapshot.status === 'error') {
    return 'error';
  }
  return 'loading';
}

/**
 * Núcleo: suscripción a una key + revalidación declarativa.
 * `loader` DEBE ser estable por key (los hooks públicos lo memoizan); el
 * efecto lo incluye en sus dependencias, así que cambiar de página/sesión
 * cambia también la clausura de carga sin fugas entre renders.
 */
function useObservableQuery<T>(
  cache: TicketingQueryCache,
  key: QueryKey | null,
  loader: () => Promise<T>,
): ObservableQuery<T> {
  const subscribe = useCallback(
    (listener: () => void) => {
      if (key === null) {
        return () => {};
      }
      return cache.subscribe(key, listener);
    },
    [cache, key],
  );

  const getSnapshot = useCallback((): QueryEntrySnapshot<T> => {
    if (key === null) {
      return IDLE_SNAPSHOT as QueryEntrySnapshot<T>;
    }
    return cache.snapshot<T>(key);
  }, [cache, key]);

  const snapshot = useSyncExternalStore(subscribe, getSnapshot, getSnapshot);

  useEffect(() => {
    if (key === null) {
      return;
    }
    if (snapshot.status === 'idle') {
      cache.fetch(key, loader);
      return;
    }
    if (snapshot.status === 'success' && !cache.isFresh(key, Date.now())) {
      cache.fetch(key, loader);
    }
  }, [cache, key, snapshot.status, loader]);

  const refetch = useCallback(() => {
    if (key !== null) {
      cache.refetch(key);
    }
  }, [cache, key]);

  const status = deriveStatus(snapshot);
  return {
    status,
    data: snapshot.data as T | null,
    error: snapshot.error,
    refreshing: status === 'loading' && snapshot.data !== null,
    refetch,
  };
}

export type IncidentsPageState = ObservableQuery<IncidentsPage>;

/** Lista paginada (US-2). Key `['incidents', sessionId, page, pageSize]`. */
export function useIncidentsPage(page: number, pageSize: number): IncidentsPageState {
  const { sessionId, cache } = useTicketing();
  const key = useMemo<QueryKey | null>(
    () => (sessionId === null ? null : incidentsQueryKey(sessionId, page, pageSize)),
    [sessionId, page, pageSize],
  );
  const loader = useCallback(
    (): Promise<IncidentsPage> => ticketingApi.listIncidents({ page, pageSize }),
    [page, pageSize],
  );
  const query = useObservableQuery(cache, key, loader);
  if (key === null) {
    // Sin sesión: estado terminal (el hook se llamó igualmente: reglas de React).
    return missingKeyState<IncidentsPage>(sessionMissingError());
  }
  return query;
}

export type IncidentDetailState = ObservableQuery<IncidentDetail>;

/**
 * Detalle (US-3). Key `['incident', sessionId, id]`: sembrada con el 201 por
 * `useCreateIncident`, la navegación post-creación no regenera tráfico. Sin id
 * (ruta degenerada/deep link) degrada al 404 uniforme del contrato SIN tocar
 * la red — no revela existencia ni provoca reintentos.
 */
export function useIncidentDetail(id: string): IncidentDetailState {
  const { sessionId, cache } = useTicketing();
  const key = useMemo<QueryKey | null>(
    () => (sessionId === null || id === '' ? null : incidentQueryKey(sessionId, id)),
    [sessionId, id],
  );
  const loader = useCallback((): Promise<IncidentDetail> => ticketingApi.getIncident(id), [id]);
  const query = useObservableQuery(cache, key, loader);

  if (key === null) {
    return {
      status: 'error',
      data: null,
      error:
        id === ''
          ? new TicketingApiError({ code: 'IncidentNotFound', status: 404 })
          : sessionMissingError(),
      refreshing: false,
      refetch: () => {},
    };
  }
  return query;
}

export interface TaxonomyState {
  readonly status: TicketingQueryStatus;
  /** Solo `is-active` (decisión ratificada del WIP: `taxonomy.ts`). */
  readonly categories: readonly TaxonomyOption[];
  readonly priorities: readonly TaxonomyOption[];
  readonly error: TicketingApiError | null;
  refetch(): void;
}

/**
 * Categorías/prioridades activas del tenant (005) para los selectores de
 * crear. Dos keys de sesión; un fallo en cualquiera deja la pantalla en error
 * con reintento (crear sin taxonomía no tiene sentido). El filtrado
 * `is-active` y el orden viven en `taxonomy.ts` (puro, testeado).
 */
export function useActiveTaxonomy(): TaxonomyState {
  const { sessionId, cache } = useTicketing();
  const categoryKey = useMemo<QueryKey | null>(
    () => (sessionId === null ? null : categoriesQueryKey(sessionId)),
    [sessionId],
  );
  const priorityKey = useMemo<QueryKey | null>(
    () => (sessionId === null ? null : prioritiesQueryKey(sessionId)),
    [sessionId],
  );
  const categoriesQuery = useObservableQuery<readonly TaxonomyOption[]>(
    cache,
    categoryKey,
    categoriesLoader,
  );
  const prioritiesQuery = useObservableQuery<readonly TaxonomyOption[]>(
    cache,
    priorityKey,
    prioritiesLoader,
  );

  const refetch = useCallback(() => {
    categoriesQuery.refetch();
    prioritiesQuery.refetch();
  }, [categoriesQuery, prioritiesQuery]);

  if (sessionId === null) {
    return {
      status: 'error',
      categories: [],
      priorities: [],
      error: sessionMissingError(),
      refetch,
    };
  }

  const failed = categoriesQuery.error ?? prioritiesQuery.error;
  const status: TicketingQueryStatus =
    failed !== null
      ? 'error'
      : categoriesQuery.status === 'success' && prioritiesQuery.status === 'success'
        ? 'success'
        : 'loading';

  return {
    status,
    categories: categoriesQuery.data ?? [],
    priorities: prioritiesQuery.data ?? [],
    error: failed,
    refetch,
  };
}

const categoriesLoader = async (): Promise<readonly TaxonomyOption[]> =>
  activeCategoryOptions(await ticketingApi.listCategories());

const prioritiesLoader = async (): Promise<readonly TaxonomyOption[]> =>
  activePriorityOptions(await ticketingApi.listPriorities());

export interface CreateIncidentState {
  readonly submitting: boolean;
  /** Lanza `TicketingApiError` normalizado (400/403/422/…) al llamador. */
  submit(input: CreateIncidentInput): Promise<CreateIncidentResult>;
}

/**
 * Alta (US-1). Tras el 201, en el callback del evento (nunca en un efecto):
 * siembra `['incident', sessionId, id]` con el cuerpo completo y barre el
 * prefijo `['incidents', sessionId]` — la lista montada bajo el modal vuelve
 * de la red y cualquier página del board compartido (D3) ve el alta. Sin toast
 * ni librería nueva (decisión ratificada de T5).
 */
export function useCreateIncident(): CreateIncidentState {
  const { sessionId, cache, invalidate } = useTicketing();
  const [submitting, setSubmitting] = useState(false);

  const submit = useCallback(
    async (input: CreateIncidentInput): Promise<CreateIncidentResult> => {
      setSubmitting(true);
      try {
        const result = await ticketingApi.createIncident(input);
        if (sessionId !== null) {
          if (result.incidentId !== '') {
            cache.setData(
              incidentQueryKey(sessionId, result.incidentId),
              result.incident as IncidentDetail,
            );
          }
          invalidate(incidentsListPrefixKey(sessionId));
        }
        return result;
      } finally {
        setSubmitting(false);
      }
    },
    [sessionId, cache, invalidate],
  );

  return { submitting, submit };
}
