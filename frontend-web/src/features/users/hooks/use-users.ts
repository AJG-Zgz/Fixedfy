import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '../../auth/auth-store';
import {
  usersApi,
  type InviteUserInput,
  type ManageUserPatch,
  type UsersListFilters,
} from '../api/users-api';

/**
 * Server-state del directorio con React Query (AGENTS §5): key `['users',
 * sessionId, filters]` (spec 003, WB-01/BK-04). El tenant NO se cifra en la key
 * porque el backend lo deriva del token; sí se incluye la identidad de sesión
 * (`sessionId` de `auth-store`, nulo sin sesión y nuevo en cada login/arranque
 * autenticado), de modo que los datos de otra sesión jamás puedan rehidratarse en
 * esta. Como refuerzo, `AuthProvider` purga TODO el caché (`queryClient.clear()`)
 * cuando la sesión termina (logout o expiración), así que la entrada anterior
 * desaparece del cliente en cuanto deja de ser válida. `keepPreviousData` evita el
 * parpadeo al paginar DENTRO de la misma sesión (misma `sessionId`).
 */

export function usersQueryKey(sessionId: string | null, filters: UsersListFilters) {
  return ['users', sessionId, filters] as const;
}

/** Prefijo común para invalidar tras mutaciones (invitar/gestionar). */
const USERS_PREFIX = ['users'] as const;

export function useUsersQuery(filters: UsersListFilters, enabled = true) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: usersQueryKey(sessionId, filters),
    queryFn: () => usersApi.listUsers(filters),
    placeholderData: keepPreviousData,
    enabled,
  });
}

interface ManageUserVariables {
  readonly userId: string;
  readonly patch: ManageUserPatch;
}

export function useInviteUser() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (input: InviteUserInput) => usersApi.inviteUser(input),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: USERS_PREFIX });
    },
  });
}

export function useManageUser() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ userId, patch }: ManageUserVariables) => usersApi.manageUser(userId, patch),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: USERS_PREFIX });
    },
  });
}
