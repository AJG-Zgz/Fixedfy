import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { useAuthStore } from '../../auth/auth-store';
import { usersApi, type UserListItem } from '../../users/api/users-api';
import {
  incidentsApi,
  type AddIncidentCommentInput,
  type AssignIncidentInput,
  type CreateIncidentInput,
  type IncidentsListFilters,
} from '../api/incidents-api';
import type { IncidentTransitionTarget } from '../lib/incident-actions';

/**
 * Server-state del ticketing con React Query (AGENTS §5, spec 006 §6). Mismo
 * patrón de keys que `use-users`/`use-taxonomy` (WB-01/BK-04 de 003):
 * `['incidents', sessionId, page, pageSize]` para la lista y `['incident',
 * sessionId, id]` para el detalle. El tenant NO se cifra en la key porque el
 * backend lo deriva SIEMPRE del JWT (AGENTS §15); `sessionId` es la identidad
 * efímera de sesión (nula sin sesión, nueva en cada login), de modo que los
 * datos de otra sesión jamás puedan rehidratarse aquí. `AuthProvider` purga el
 * caché completo al terminar la sesión, como refuerzo. La key de lista incluye
 * `pageSize` además de `page` (spec dice `['incidents', sessionId, page]`; el
 * tamaño de página también cambia la proyección y no puede compartir entrada de
 * caché — desviación documentada, el prefijo se mantiene).
 *
 * `keepPreviousData` (patrón users): paginar dentro de la misma sesión no
 * parpadea ni deja la tabla vacía mientras viaja la página nueva.
 */

export function incidentsQueryKey(sessionId: string | null, filters: IncidentsListFilters) {
  return ['incidents', sessionId, filters.page, filters.pageSize] as const;
}

export function incidentQueryKey(sessionId: string | null, id: string) {
  return ['incident', sessionId, id] as const;
}

/** Prefijos para invalidar tras crear (la lista del tenant cambia de contenido). */
const INCIDENTS_LIST_PREFIX = ['incidents'] as const;

export function useIncidentsQuery(filters: IncidentsListFilters, enabled = true) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: incidentsQueryKey(sessionId, filters),
    queryFn: () => incidentsApi.listIncidents(filters),
    placeholderData: keepPreviousData,
    enabled,
  });
}

export function useIncidentQuery(id: string | null, enabled = true) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: incidentQueryKey(sessionId, id ?? ''),
    queryFn: () => incidentsApi.getIncident(id ?? ''),
    enabled: enabled && id !== null && id !== '',
  });
}

export function useCreateIncident() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (input: CreateIncidentInput) => incidentsApi.createIncident(input),
    onSuccess: () => {
      // Board compartido (D3): cualquier página de la lista de ESTE tenant ve el
      // alta nueva al volver; `sessionId` en la key acota el barrido a la sesión.
      void queryClient.invalidateQueries({ queryKey: INCIDENTS_LIST_PREFIX });
    },
  });
}

/* ────────────────────────────── Spec 007 (T5): ciclo de vida ────────────────────────────── */

/**
 * Invalidación tras una mutación de ciclo de vida: el DETALLE de la incidencia
 * (estado, asignación, conversación y timeline viajan todos ahí — lectura
 * canónica) y TODAS las páginas de la LISTA del patrón 006 (`['incidents',
 * sessionId, page, pageSize]`; el chip de estado y el asignado cambian en el
 * board compartido D3). Cada mutación la aplica sobre SU id; la lista se barre
 * por prefijo porque `keepPreviousData` puede tener varias páginas montadas.
 */
interface TransitionVariables {
  readonly id: string;
  readonly to: IncidentTransitionTarget;
}

/**
 * Transición de estado (US-1). Éxito: invalida detalle+lista (200 devuelve
 * `IncidentStateResponse`, pero el timeline/conversación canónicos se releen).
 * Conflicto paralelo o carrera del board (409 `InvalidTransition`): la UI
 * quedaría desincronizada, así que TAMBIÉN se invalida para releer el estado
 * real antes de pintar el error (determinista, spec §4 US-1).
 */
export function useTransitionIncident() {
  const queryClient = useQueryClient();
  const sessionId = useAuthStore((state) => state.sessionId);
  return useMutation({
    mutationFn: ({ id, to }: TransitionVariables) => incidentsApi.transitionIncident(id, to),
    onSuccess: (_result, variables) => {
      void queryClient.invalidateQueries({ queryKey: incidentQueryKey(sessionId, variables.id) });
      void queryClient.invalidateQueries({ queryKey: INCIDENTS_LIST_PREFIX });
    },
    onError: (error, variables) => {
      if (toAuthApiError(error).status === 409) {
        void queryClient.invalidateQueries({ queryKey: incidentQueryKey(sessionId, variables.id) });
        void queryClient.invalidateQueries({ queryKey: INCIDENTS_LIST_PREFIX });
      }
    },
  });
}

interface AssignVariables extends AssignIncidentInput {
  readonly id: string;
}

/**
 * Asignación manual o round-robin (US-2). Mismos reintentos de sincronía que la
 * transición: 409 `AlreadyAssigned` significa que OTRO actor ya tomó la
 * incidencia — se invalida para mostrar al asignado real junto al mensaje.
 */
export function useAssignIncident() {
  const queryClient = useQueryClient();
  const sessionId = useAuthStore((state) => state.sessionId);
  return useMutation({
    mutationFn: ({ id, ...input }: AssignVariables) => incidentsApi.assignIncident(id, input),
    onSuccess: (_result, variables) => {
      void queryClient.invalidateQueries({ queryKey: incidentQueryKey(sessionId, variables.id) });
      void queryClient.invalidateQueries({ queryKey: INCIDENTS_LIST_PREFIX });
    },
    onError: (error, variables) => {
      if (toAuthApiError(error).status === 409) {
        void queryClient.invalidateQueries({ queryKey: incidentQueryKey(sessionId, variables.id) });
        void queryClient.invalidateQueries({ queryKey: INCIDENTS_LIST_PREFIX });
      }
    },
  });
}

interface CommentVariables extends AddIncidentCommentInput {
  readonly id: string;
}

/**
 * Comentario público/interno (US-3). Solo invalida el DETALLE: la conversación y
 * la entrada de timeline viven en su lectura canónica; la lista no cambia de
 * proyección (sin comentarios por contrato).
 */
export function useAddIncidentComment() {
  const queryClient = useQueryClient();
  const sessionId = useAuthStore((state) => state.sessionId);
  return useMutation({
    mutationFn: ({ id, ...input }: CommentVariables) =>
      incidentsApi.addIncidentComment(id, input),
    onSuccess: (_result, variables) => {
      void queryClient.invalidateQueries({ queryKey: incidentQueryKey(sessionId, variables.id) });
    },
  });
}

/* ────────────────────────────── Spec 008 (T5): adjuntos ────────────────────────────── */

interface UploadAttachmentVariables {
  readonly id: string;
  readonly file: File;
}

/**
 * Subida de adjunto (spec 008 US-1). Solo invalida el DETALLE: `attachments`
 * viaja en su lectura canónica (008 §5) y la LISTA no cambia de proyección
 * (los adjuntos no están en el item de lista — mismo criterio que el
 * comentario de 007). El 201 se descarta tras invalidar: la fuente de verdad
 * del listado (orden DESC incluido) es la relectura del detalle.
 */
export function useUploadIncidentAttachment() {
  const queryClient = useQueryClient();
  const sessionId = useAuthStore((state) => state.sessionId);
  return useMutation({
    mutationFn: ({ id, file }: UploadAttachmentVariables) =>
      incidentsApi.uploadIncidentAttachment(id, file),
    onSuccess: (_result, variables) => {
      void queryClient.invalidateQueries({ queryKey: incidentQueryKey(sessionId, variables.id) });
    },
  });
}

/**
 * Pool visible para el selector manual (solo TenantAdmin, ver capacidades):
 * members Agent/TenantAdmin ACTIVOS del tenant vía `GET /users` de 003 (expose
 * `role`/`status`/`email`). DOS lecturas filtradas (el filtro `role` es de un
 * solo valor; techo de contrato `pageSize: 100`); el orden de entrega del
 * backend se respeta (Agents primero, luego Admins — los TenantAdmin se asignan
 * manualmente, D3). Limitación MVP REPORTADA: un Agent sin `User:List` no puede
 * listar el directorio ni existe endpoint de pool → su panel es SOLO auto-assign.
 */
export const ASSIGNABLE_PAGE_SIZE = 100;

export function assignableQueryKey(sessionId: string | null) {
  return ['incident-caps', 'assignable', sessionId] as const;
}

function isAssignableUser(user: UserListItem): boolean {
  return user.status === 'active' && (user.role === 'Agent' || user.role === 'TenantAdmin');
}

export function useAssignableUsers(enabled: boolean) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: assignableQueryKey(sessionId),
    queryFn: async (): Promise<readonly UserListItem[]> => {
      const [agents, admins] = await Promise.all([
        usersApi.listUsers({
          page: 1,
          pageSize: ASSIGNABLE_PAGE_SIZE,
          status: 'active',
          role: 'Agent',
        }),
        usersApi.listUsers({
          page: 1,
          pageSize: ASSIGNABLE_PAGE_SIZE,
          status: 'active',
          role: 'TenantAdmin',
        }),
      ]);
      return [...agents.items, ...admins.items].filter(isAssignableUser);
    },
    enabled,
    staleTime: 60_000,
  });
}
