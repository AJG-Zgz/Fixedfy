import { QueryClient } from '@tanstack/react-query';

/**
 * Fábrica del cliente de React Query v5 (AGENTS.md §5). Se expone como
 * fábrica para poder aislar cachés en tests; las query keys del negocio siguen
 * el patrón ['<recurso>', <identidad>, filters] (005+: tenant; WB-01/BK-04 usa la
 * identidad de sesión `sessionId`).
 *
 * Ciclo de vida del caché (WB-01/BK-04): la fábrica NO conoce la sesión (vive
 * fuera del árbol React), así que la purga se asocia por eventos: `AuthProvider`
 * (montado dentro de `QueryClientProvider`) llama `queryClient.clear()` cuando el
 * store notifica fin de sesión (logout) o expiración. Como refuerzo, las keys de
 * datos de servidor llevan `sessionId` para que otra sesión nunca rehidrate A.
 */
export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        retry: 1,
        staleTime: 30_000,
        refetchOnWindowFocus: false,
      },
      mutations: {
        retry: 0,
      },
    },
  });
}
