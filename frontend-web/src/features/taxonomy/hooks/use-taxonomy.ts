import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '../../auth/auth-store';
import { usersApi } from '../../users/api/users-api';
import {
  taxonomyApi,
  type CreateCategoryInput,
  type CreatePriorityInput,
  type UpdateCategoryPatch,
  type UpdatePriorityPatch,
} from '../api/taxonomy-api';

/**
 * Server-state de la taxonomía con React Query (AGENTS §5, spec 005 §6). Mismo
 * patrón de keys que `use-users` (WB-01/BK-04 de 003): `['categories',
 * sessionId]` / `['priorities', sessionId]`. El tenant NO se cifra en la key
 * porque el backend lo deriva SIEMPRE del JWT (AGENTS §15); `sessionId` es la
 * identidad efímera de sesión (nula sin sesión, nueva en cada login), de modo
 * que los datos de otra sesión jamás puedan rehidratarse aquí. `AuthProvider`
 * purga el caché completo al terminar la sesión, como refuerzo.
 *
 * Semilla perezosa (US-1): el primer `list*` de un tenant vacío SIEMBRA los
 * defaults en el backend y la respuesta ya los contiene — la UI no necesita un
 * flujo especial para tenants nuevos.
 */

export function categoriesQueryKey(sessionId: string | null) {
  return ['categories', sessionId] as const;
}

export function prioritiesQueryKey(sessionId: string | null) {
  return ['priorities', sessionId] as const;
}

/** Prefijos para invalidar tras crear/editar/desactivar (spec §6). */
const CATEGORIES_PREFIX = ['categories'] as const;
const PRIORITIES_PREFIX = ['priorities'] as const;

export function useCategoriesQuery(enabled = true) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: categoriesQueryKey(sessionId),
    queryFn: () => taxonomyApi.listCategories(),
    enabled,
  });
}

export function usePrioritiesQuery(enabled = true) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: prioritiesQueryKey(sessionId),
    queryFn: () => taxonomyApi.listPriorities(),
    enabled,
  });
}

interface UpdateCategoryVariables {
  readonly id: string;
  readonly patch: UpdateCategoryPatch;
}

interface UpdatePriorityVariables {
  readonly id: string;
  readonly patch: UpdatePriorityPatch;
}

export function useCreateCategory() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (input: CreateCategoryInput) => taxonomyApi.createCategory(input),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: CATEGORIES_PREFIX });
    },
  });
}

export function useUpdateCategory() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, patch }: UpdateCategoryVariables) => taxonomyApi.updateCategory(id, patch),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: CATEGORIES_PREFIX });
    },
  });
}

export function useCreatePriority() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (input: CreatePriorityInput) => taxonomyApi.createPriority(input),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: PRIORITIES_PREFIX });
    },
  });
}

export function useUpdatePriority() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, patch }: UpdatePriorityVariables) => taxonomyApi.updatePriority(id, patch),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: PRIORITIES_PREFIX });
    },
  });
}

/**
 * Gate de UI «solo TenantAdmin» (spec 005 §6, decisión D-T5-1 a ratificar).
 *
 * El JWT no expone rol ni permisos (D5 de 003: la autoridad resuelve la
 * membership en BD por petición) y el contrato MVP no tiene endpoint `/me` con
 * rol, así que la UI NO puede observar `Tenant:Configure` directamente. Para
 * cumplir «pantalla visible solo al Admin» sin falsear la autorización, la
 * página sondea un endpoint admin-único ya existente: `GET /users` requiere
 * `User:List`, que el catálogo de 003 asigna SOLO a TenantAdmin (Agent/Reporter
 * reciben 403). Es UX — como el enlace `/users` de 003 y el gate visual de 004 —:
 * la autoridad sigue siendo el backend, que deniega cada mutación con
 * `403 Forbidden` aunque alguien manipule el render.
 *
 * Coste: una lectura paginada mínima (`pageSize: 1`); comparte la caché de
 * React Query con el resto de la sesión bajo una key propia de la pantalla.
 */
export const TAXONOMY_PROBE_PAGE_SIZE = 1;

export function useTaxonomyAdminProbe(enabled: boolean) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: ['taxonomy', 'admin-probe', sessionId] as const,
    queryFn: () =>
      usersApi.listUsers({ page: 1, pageSize: TAXONOMY_PROBE_PAGE_SIZE }),
    enabled,
    staleTime: 60_000,
  });
}
