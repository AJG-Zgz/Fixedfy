import { useTranslation } from 'react-i18next';
import type { NotificationItem } from '../api/notifications-api';
import { notificationTypeKey } from '../lib/notification-labels';
import { formatNotificationTime } from '../lib/notification-time';

/**
 * Fila del feed de notificaciones (spec 009 T4). Item NO leído: botón con
 * nombre accesible «<tipo> — marcar como leída» (la acción de marcado es el
 * propósito del click, US-4) + indicador «SinLeer» doble: punto visual
 * (`aria-hidden`) y texto visualmente oculto — el estado nunca se comunica
 * solo por color/estilo (a11y). Item ya leído: fila estática sin acción.
 * Contenido mínimamente informativo: tipo traducido (nunca el string crudo del
 * cable), `reference` SOLO si viene (`incident-created`), fecha relativa. Sin
 * `dangerouslySetInnerHTML`: React escapa todo texto (OWASP XSS).
 */
interface NotificationItemRowProps {
  readonly item: NotificationItem;
  readonly language: string;
  readonly onMarkRead: (id: string) => void;
  /** Id de la mutación en vuelo (deshabilita SOLO esa fila mientras viaja el POST). */
  readonly pendingId: string | null;
}

export function NotificationItemRow({ item, language, onMarkRead, pendingId }: NotificationItemRowProps) {
  const { t } = useTranslation();
  const id = item.id ?? '';
  const read = item['read-at'] !== null && item['read-at'] !== undefined;
  const typeLabel = t(notificationTypeKey(item.type));
  const time = formatNotificationTime(item['occurred-at'], language, (key, options) =>
    options === undefined ? t(key) : t(key, options),
  );
  const reference = item.reference ?? '';

  const body = (
    <>
      {!read && (
        <span className="notifications__unread-marker" aria-hidden="true">
          •
        </span>
      )}
      <span className="notifications__item-main">
        <span className="notifications__item-type">{typeLabel}</span>
        {reference !== '' && <span className="notifications__item-reference">{reference}</span>}
        {!read && <span className="visually-hidden">{t('notifications.unread')}</span>}
      </span>
      <span className="notifications__item-time">{time}</span>
    </>
  );

  if (read) {
    return <li className="notifications__item notifications__item--read">{body}</li>;
  }

  return (
    <li className="notifications__item">
      <button
        type="button"
        className="notifications__item-button"
        disabled={id === '' || pendingId === id}
        aria-label={t('notifications.markReadAria', { type: typeLabel })}
        onClick={() => {
          if (id !== '') {
            onMarkRead(id);
          }
        }}
      >
        {body}
      </button>
    </li>
  );
}
