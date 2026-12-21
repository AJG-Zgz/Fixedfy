import { useCallback, useEffect, useMemo, useState, useSyncExternalStore } from 'react';

import {
  ticketingApi,
  type AddCommentInput,
  type AssignInput,
  type CreateIncidentInput,
  type CreateIncidentResult,
  type IncidentAttachment,
  type IncidentComment,
  type IncidentDetail,
  type IncidentState,
  type IncidentsPage,
  type TransitionTarget,
  type UploadAttachmentInput,
} from './ticketing-api';
import {
  IDLE_SNAPSHOT,
  type QueryEntrySnapshot,
  type QueryKey,
  TicketingQueryCache,
} from './ticketing-cache';
import { useTicketing } from './ticketing-context';
import { TicketingApiError } from './ticketing-errors';
import { canAssignRole, canCommentInternalRole, type TicketingRole } from './incident-lifecycle';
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

/**
 * ── Mutaciones del ciclo de vida (spec 007 §7, tarea T6) ───────────────────
 *
 * Patrón idéntico a `useCreateIncident` de 006: se lanzan desde el callback del
 * evento (nunca en un efecto), y tras cada mutación se INVALIDA la entrada de
 * detalle (`['incident', sessionId, id]`) y el prefijo de lista
 * (`['incidents', sessionId]`) para que la lectura cacheada vuelva de la red con
 * el estado canónico (nuevo `status`/`assigned-to`, `comments` y `timeline`
 * actualizados). La respuesta 200 de transition/assign (`IncidentStateResponse`)
 * NO siembra el detalle: le faltan `comments`/`timeline`, y refrescar desde el
 * servidor es la fuente de verdad (D4). El error (`TicketingApiError`) se
 * propaga al llamador para traducirlo por código (`incident.errors.*`).
 *
 * `reconcileOnConflict`: ante un 409 (transición paralela perdedora,
 * `AlreadyAssigned`, o comentario en `Closed`) también se invalida el detalle,
 * porque el conflicto implica que el estado en pantalla quedó obsoleto y la UI
 * debe reflejar el estado real tras el error (mismo criterio que la invalidación
 * por divergencia del guard de estado en memoria del backend, T4).
 */
function reconcile(cache: TicketingQueryCache, sessionId: string, id: string): void {
  // Detalle exacto + todas las páginas del board: la fila puede cambiar de
  // estado o de asignado tras la mutación.
  cache.invalidatePrefix(incidentQueryKey(sessionId, id));
  cache.invalidatePrefix(incidentsListPrefixKey(sessionId));
}

export interface MutationState<TInput, TResult> {
  readonly pending: boolean;
  /** Lanza `TicketingApiError` normalizado (403/409/422/404/400) al llamador. */
  mutate(input: TInput): Promise<TResult>;
}

/** `POST /{id}/transition {to}` (US-1). `to` kebab EXACTO (D5). */
export function useTransitionIncident(id: string): MutationState<TransitionTarget, IncidentState> {
  const { sessionId, cache } = useTicketing();
  const [pending, setPending] = useState(false);

  const mutate = useCallback(
    async (to: TransitionTarget): Promise<IncidentState> => {
      setPending(true);
      try {
        const state = await ticketingApi.transitionIncident(id, to);
        if (sessionId !== null && id !== '') {
          reconcile(cache, sessionId, id);
        }
        return state;
      } catch (cause) {
        if (sessionId !== null && id !== '' && isConflict(cause)) {
          reconcile(cache, sessionId, id);
        }
        throw cause;
      } finally {
        setPending(false);
      }
    },
    [sessionId, cache, id],
  );

  return { pending, mutate };
}

/** `POST /{id}/assign` (US-2, auto round-robin o manual). */
export function useAssignIncident(id: string): MutationState<AssignInput, IncidentState> {
  const { sessionId, cache } = useTicketing();
  const [pending, setPending] = useState(false);

  const mutate = useCallback(
    async (input: AssignInput): Promise<IncidentState> => {
      setPending(true);
      try {
        const state = await ticketingApi.assignIncident(id, input);
        if (sessionId !== null && id !== '') {
          reconcile(cache, sessionId, id);
        }
        return state;
      } catch (cause) {
        // 409 AlreadyAssigned ⇒ el detalle ya muestra el asignado real: reconciliar.
        if (sessionId !== null && id !== '' && isConflict(cause)) {
          reconcile(cache, sessionId, id);
        }
        throw cause;
      } finally {
        setPending(false);
      }
    },
    [sessionId, cache, id],
  );

  return { pending, mutate };
}

/** `POST /{id}/comments {body, is-internal?}` (US-3). */
export function useAddIncidentComment(id: string): MutationState<AddCommentInput, IncidentComment> {
  const { sessionId, cache } = useTicketing();
  const [pending, setPending] = useState(false);

  const mutate = useCallback(
    async (input: AddCommentInput): Promise<IncidentComment> => {
      setPending(true);
      try {
        const comment = await ticketingApi.addComment(id, input);
        if (sessionId !== null && id !== '') {
          reconcile(cache, sessionId, id);
        }
        return comment;
      } catch (cause) {
        // 409 (comentario en Closed, D8) ⇒ el detalle cambió de estado bajo
        // nosotros: reconciliar para no dejar un compositor imposible en pantalla.
        if (sessionId !== null && id !== '' && isConflict(cause)) {
          reconcile(cache, sessionId, id);
        }
        throw cause;
      } finally {
        setPending(false);
      }
    },
    [sessionId, cache, id],
  );

  return { pending, mutate };
}

/** True solo para el 409 de conflicto de estado del contrato 007. */
function isConflict(cause: unknown): boolean {
  return cause instanceof TicketingApiError && cause.status === 409;
}

/**
 * `POST /{id}/attachments` multipart (spec 008 US-1, D1/D2). Mismo patrón de
 * reconciliación que 007: tras el 201 se invalida el detalle
 * (`['incident', sessionId, id]`, donde viven los `attachments` del contrato) y
 * el prefijo de lista; el compositor de subida NUNCA siembra la caché a mano —
 * la fuente de verdad del listado es el `GET /{id}` refrescado (D4: metadatos
 * canónicos del backend, con `uploaded-by-email` resuelto). El 409 (`Closed`,
 * D2) también reconcilia: el estado en pantalla quedó obsoleto.
 *
 * Los errores `413`/`415`/`422`/`403` (`UploadForbidden`/`QuotaExceeded`) NO
 * mutan el estado del agregado: se propagan al llamador para traducirlos por
 * código (`incident.errors.*`) sin invalidar nada (cero tráfico extra).
 */
export function useUploadIncidentAttachment(
  id: string,
): MutationState<UploadAttachmentInput, IncidentAttachment> {
  const { sessionId, cache } = useTicketing();
  const [pending, setPending] = useState(false);

  const mutate = useCallback(
    async (input: UploadAttachmentInput): Promise<IncidentAttachment> => {
      setPending(true);
      try {
        const result = await ticketingApi.uploadIncidentAttachment(id, input);
        if (sessionId !== null && id !== '') {
          reconcile(cache, sessionId, id);
        }
        return result.attachment;
      } catch (cause) {
        // 409 (incidencia `Closed` bajo nuestros pies, D2) ⇒ reconciliar.
        if (sessionId !== null && id !== '' && isConflict(cause)) {
          reconcile(cache, sessionId, id);
        }
        throw cause;
      } finally {
        setPending(false);
      }
    },
    [sessionId, cache, id],
  );

  return { pending, mutate };
}

export interface IncidentCapabilities {
  /** Rol efectivo del caller (ver `TicketingContextValue.role`; `null` si no hay señal). */
  readonly role: TicketingRole | null;
  /** Render de acciones de asignación (`Incident:Assign`, D2). La autoridad es el backend. */
  readonly canAssign: boolean;
  /** Render de la marca «Interno» (`Incident:CommentInternal`, D9). */
  readonly canCommentInternal: boolean;
}

/**
 * Capacidades del actor para GOBERNAR SOLO EL RENDER (spec 007 §7). Lee el `role`
 * del contexto y aplica la matriz D2/D9. NO autoriza: un `false` oculta una acción
 * que el backend rechazaría de todos modos (403); un `true` (o `role` desconocido
 * degradado a Agent-like) muestra una acción cuyo resultado arbitra SIEMPRE el
 * servidor. El `role` móvil se deriva defensivamente de un claim opcional (hoy
 * ausente) — ver el bloque de limitación en `ticketing-context.tsx`.
 */
export function useIncidentCapabilities(): IncidentCapabilities {
  const { role } = useTicketing();
  return {
    role,
    canAssign: canAssignRole(role),
    canCommentInternal: canCommentInternalRole(role),
  };
}
