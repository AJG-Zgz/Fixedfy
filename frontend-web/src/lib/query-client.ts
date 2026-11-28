import { QueryClient } from '@tanstack/react-query';

/**
 * Fábrica del cliente de React Query v5 (AGENTS.md §5). Se expone como
 * fábrica para poder aislar cachés en tests; las query keys del negocio
 * seguirán el patrón ['<recurso>', tenant, filters] cuando lleguen 005+.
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
