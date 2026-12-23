import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { toAuthApiError } from '../../auth/api/auth-errors';
import {
  feedItemsFromPages,
  useMarkNotificationRead,
  useNotificationsFeedQuery,
} from '../hooks/use-notifications';
import { NotificationItemRow } from './NotificationItemRow';

/**
 * Panel/dropdown del feed de notificaciones (spec 009 T4, US-4). Lista
 * incremental con botón «Cargar más» (no scroll infinito: MVP determinista y
 * testeable), cada item con tipo traducido + `reference` si viene + fecha
 * relativa + estado leído/no leído. Estados: carga (`role="status"`), error
 * (`role="alert"` + reintento con `common.retry`), vacío y datos.
 *
 * El 404 `NotificationNotFound` del marcado se TOLERA sin mensaje: es el caso
 * «item ya borrado/ajeno» (imposible por contrato del feed propio, defensa) y
 * la invalidación de `onSettled` relee el feed y el badge — la UI se alinea
 * con la autoridad sin texto técnico (AGENTS: nada de PII/detalles internos).
 *
 * A11y: el panel es una región etiquetada (`aria-label`) con foco inicial al
 * abrir (lista accesible por Tab; Escape y click fuera los gestiona la campana
 * y devuelven el foco al botón). Ninguna acción depende del ratón: cada marcado
 * es un `button` real.
 */
interface NotificationFeedPanelProps {
  readonly panelId: string;
}

export function NotificationFeedPanel({ panelId }: NotificationFeedPanelProps) {
  const { t, i18n } = useTranslation();
  const language = i18n.language;
  const panelRef = useRef<HTMLDivElement>(null);
  const feed = useNotificationsFeedQuery();
  const markRead = useMarkNotificationRead();

  // Foco inicial en el panel al abrir (patrón ModalDialog de 004: el contenedor
  // con tabIndex -1 recibe el foco y el orden natural llega a los items).
  useEffect(() => {
    panelRef.current?.focus();
  }, []);

  const items = feedItemsFromPages(feed.data?.pages);
  const markReadError = markRead.isError ? toAuthApiError(markRead.error) : null;
  const showMarkReadError = markReadError !== null && markReadError.code !== 'NotificationNotFound';

  return (
    <div
      className="notifications__panel"
      id={panelId}
      ref={panelRef}
      role="region"
      aria-label={t('notifications.panelLabel')}
      tabIndex={-1}
    >
      {feed.isPending && (
        <p className="notifications__status" role="status">
          {t('notifications.loading')}
        </p>
      )}
      {feed.isError && (
        <div className="notifications__error" role="alert">
          <p className="notifications__status">{t('notifications.error.feed')}</p>
          <button type="button" className="btn btn-secondary btn--sm" onClick={() => void feed.refetch()}>
            {t('common.retry')}
          </button>
        </div>
      )}
      {!feed.isPending && !feed.isError && items.length === 0 && (
        <p className="notifications__empty">{t('notifications.empty')}</p>
      )}
      {items.length > 0 && (
        <>
          <ul className="notifications__list">
            {items.map((item, index) => (
              <NotificationItemRow
                // El id puede faltar (contrato defensivo): índice como último recurso.
                key={item.id ?? `row-${String(index)}`}
                item={item}
                language={language}
                onMarkRead={(id) => {
                  markRead.mutate(id);
                }}
                pendingId={markRead.isPending ? markRead.variables : null}
              />
            ))}
          </ul>
          {showMarkReadError && (
            <p className="notifications__status notifications__status--error" role="alert">
              {t('notifications.error.markRead')}
            </p>
          )}
          {feed.hasNextPage ? (
            <button
              type="button"
              className="btn btn-secondary btn--sm notifications__load-more"
              disabled={feed.isFetchingNextPage}
              aria-busy={feed.isFetchingNextPage}
              onClick={() => void feed.fetchNextPage()}
            >
              {t('notifications.loadMore')}
            </button>
          ) : null}
        </>
      )}
    </div>
  );
}
