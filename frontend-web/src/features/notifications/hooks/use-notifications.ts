import { keepPreviousData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '../../auth/auth-store';
import {
  NOTIFICATIONS_FEED_PAGE_SIZE,
  notificationsApi,
  type NotificationsFeedPage,
} from '../api/notifications-api';

/**
 * Server-state del feed de notificaciones (spec 009 T4; AGENTS §5 React Query).
 * Keys con el patrón del repo `['<recurso>', <sub>, sessionId, filters]`
 * (003 WB-01/BK-04): el tenant NO se cifra — el backend lo deriva del JWT
 * (AGENTS §15) — y `sessionId` impide rehidratar datos de otra sesión
 * (`AuthProvider` purga el caché al cerrar, refuerzo).
 *
 * Decisión de refresco (documentada en el informe T4): SIN websockets (fuera de
 * alcance) → el badge sondea `unread-count` con `refetchInterval` de 30 s
 * (misma caducidad que el `staleTime` global de `createQueryClient`; ligero,
 * una fila count) + invalidación inmediata tras marcar leída. El feed NO
 * sondea: se lee al abrir el panel (stale ⇒ revalida en montante, patrón
 * `useIncidentsQuery` con `keepPreviousData` para que «cargar más» no vacíe la
 * lista mientras viaja la página) y se invalida tras cada marca de lectura.
 * `refetchOnWindowFocus` sigue `false` (default global): evitar ruido en focus.
 */

/** Caducidad del sondeo del badge (ms). */
export const NOTIFICATIONS_POLL_INTERVAL_MS = 30_000;

/** Prefijo común: invalida a la vez badge y feed tras mutar. */
const NOTIFICATIONS_PREFIX = ['notifications'] as const;

export function unreadCountQueryKey(sessionId: string | null) {
  return ['notifications', 'unread-count', sessionId] as const;
}

export function notificationsFeedQueryKey(sessionId: string | null, unread: boolean | undefined) {
  return ['notifications', 'feed', sessionId, unread ?? 'all'] as const;
}

/** Contador del badge; solo corre con sesión activa. */
export function useUnreadCountQuery(enabled = true) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useQuery({
    queryKey: unreadCountQueryKey(sessionId),
    queryFn: () => notificationsApi.getUnreadCount(),
    enabled: enabled && sessionId !== null,
    refetchInterval: NOTIFICATIONS_POLL_INTERVAL_MS,
  });
}

/**
 * Feed paginado del panel de la campana (carga incremental con «Cargar más»;
 * `useInfiniteQuery` acumula páginas sin re-query de la 1..n, y la invalidación
 * tras marcar leída refresca TODAS las páginas montadas — encaje natural del
 * patrón de lista del repo para un appending feed, no una tabla paginada).
 */
export function useNotificationsFeedQuery(enabled = true) {
  const sessionId = useAuthStore((state) => state.sessionId);
  return useInfiniteQuery({
    queryKey: notificationsFeedQueryKey(sessionId, undefined),
    queryFn: ({ pageParam }) =>
      notificationsApi.listNotifications({
        page: pageParam,
        pageSize: NOTIFICATIONS_FEED_PAGE_SIZE,
      }),
    initialPageParam: 1,
    getNextPageParam: (lastPage, allPages): number | undefined => {
      const loaded = allPages.reduce((total, page) => total + page.items.length, 0);
      if (lastPage.items.length === 0 || loaded >= lastPage.totalCount) {
        return undefined;
      }
      return allPages.length + 1;
    },
    placeholderData: keepPreviousData,
    enabled: enabled && sessionId !== null,
  });
}

/**
 * Marca de lectura (US-4). `onSettled` invalida el prefijo completo tanto en
 * éxito como en fallo: el 404 `NotificationNotFound` (item ya borrado/ajeno —
 * imposible por contrato de feed, defensa) se TOLERA así, la relectura retira
 * el item y alinea el badge sin mensaje de error. Éxito: badge y feed se
 * refacen de fuente autoritativa (sin optimismo: una sola fila en vuelo, MVP).
 */
export function useMarkNotificationRead() {
  const queryClient = useQueryClient();
  return useMutation<unknown, unknown, string>({
    mutationFn: (id: string) => notificationsApi.markAsRead(id),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: NOTIFICATIONS_PREFIX });
    },
  });
}

/** Proyección plana de las páginas del feed (orden del backend: DESC occurred-at). */
export function feedItemsFromPages(pages: readonly NotificationsFeedPage[] | undefined) {
  return (pages ?? []).flatMap((page) => [...page.items]);
}
