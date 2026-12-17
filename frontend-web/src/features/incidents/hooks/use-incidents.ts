import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '../../auth/auth-store';
import { incidentsApi, type CreateIncidentInput, type IncidentsListFilters } from '../api/incidents-api';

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
