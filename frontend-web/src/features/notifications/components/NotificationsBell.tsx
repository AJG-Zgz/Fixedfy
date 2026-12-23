import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useUnreadCountQuery } from '../hooks/use-notifications';
import { NotificationFeedPanel } from './NotificationFeedPanel';

/**
 * Campana de notificaciones en la cabecera del shell (spec 009 T4, US-4).
 * Patrón *disclosure* accesible: botón con nombre (incluiría el contador de no
 * leídas en el nombre accesible — «Notificaciones, 3 sin leer» — para que un
 * lector de pantalla no dependa del badge visual), `aria-expanded` +
 * `aria-controls`, panel que se abre/cierra con el botón, se cierra con
 * `Escape` o click fuera y DEVUELVE el foco al botón (patrón ModalDialog de
 * 004; sin roles de menú, el contenido es una lista de acciones).
 *
 * Badge: contador del `unread-count` (React Query, sondeo 30 s + invalidación
 * tras marcar leída — decisión documentada, NO websockets); oculto con 0 y
 * topado a 99+ para no romper la cabecera. Un fallo del contador no rompe el
 * header: el badge simplemente no aparece (lectura sin autoridad visible).
 */
const BADGE_MAX = 99;

export function NotificationsBell() {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const containerRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const unreadQuery = useUnreadCountQuery();
  const count = unreadQuery.data ?? 0;

  const close = (): void => {
    setOpen(false);
    buttonRef.current?.focus();
  };

  // Click fuera del contenedor: cierra (solo con el panel montado).
  useEffect(() => {
    if (!open) {
      return;
    }
    const onPointerDown = (event: PointerEvent): void => {
      const container = containerRef.current;
      if (container !== null && event.target instanceof Node && !container.contains(event.target)) {
        setOpen(false);
      }
    };
    document.addEventListener('pointerdown', onPointerDown);
    return () => {
      document.removeEventListener('pointerdown', onPointerDown);
    };
  }, [open]);

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>): void => {
    if (event.key === 'Escape' && open) {
      event.stopPropagation();
      close();
    }
  };

  const badgeLabel =
    count > 0 ? t('notifications.labelUnread', { count }) : undefined;
  const accessibleName =
    badgeLabel === undefined ? t('notifications.title') : `${t('notifications.title')} — ${badgeLabel}`;
  const badgeText = count > BADGE_MAX ? `${String(BADGE_MAX)}+` : String(count);

  return (
    <div className="notifications" ref={containerRef} onKeyDown={onKeyDown}>
      <button
        type="button"
        className="notifications__button"
        ref={buttonRef}
        aria-label={accessibleName}
        aria-expanded={open}
        aria-controls="notifications-panel"
        onClick={() => {
          setOpen((current) => !current);
        }}
      >
        <span className="notifications__icon" aria-hidden="true">
          🔔
        </span>
        {count > 0 && (
          <span className="notifications__badge" aria-hidden="true">
            {badgeText}
          </span>
        )}
      </button>
      {open && <NotificationFeedPanel panelId="notifications-panel" />}
    </div>
  );
}
