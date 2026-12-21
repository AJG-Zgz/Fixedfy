import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import type { MouseEvent } from 'react';
import type { IncidentListItem } from '../api/incidents-api';
import { IncidentStatusBadge } from './IncidentStatusBadge';
import { incidentDetailPath } from '../lib/incident-routes';
import { formatIncidentDate } from '../lib/incident-form';

/**
 * Tabla del board (spec 006 US-2, D3: tablero compartido del tenant).
 *
 * Decisiones de presentación:
 * - Orden: el que entrega el backend (`Reference` DESC ≡ `created-at` DESC,
 *   T3b/F-01 ratificado); la UI NO reordena ni filtra.
 * - Columnas del contrato de lista: `reference`, `title`, `status` (chip, con
 *   los estados de 007 `InProgress/Resolved/Closed` + fallback), `category-name`,
 *   `priority-name`, `created-by-email`, `created-at` y `assigned-to-email`
 *   (007; `""` = sin asignar o id no resuelto → clave i18n de fallback).
 *   `description` no existe en la lista (solo en el detalle, US-2) y la tabla
 *   no la pide.
 * - Fila → detalle: el acceso CANÓNICO es un enlace en el título (teclado y
 *   lectores de pantalla; WCAG: nada depende del ratón). El `onClick` de la
 *   fila es una comodidad del ratón que navega por el router a la misma ruta
 *   (`onOpen`), sin roles falsos (la fila no simula ser botón).
 * - Campos ausentes (contrato defensivo, todo opcional): claves i18n de
 *   fallback, nunca crudo técnico. Sin `id` no hay enlace ni fila clicable.
 * - A11y: tabla semántica (`caption`, `th scope`), foco visible global.
 */

interface IncidentsTableProps {
  readonly items: readonly IncidentListItem[];
  readonly language: string;
  /** Navegación SPA al detalle (la página inyecta `useNavigate`). */
  readonly onOpen: (id: string) => void;
}

/** Verdadero si el clic nació dentro de un enlace (el enlace ya navega solo). */
function isInteractiveTarget(target: EventTarget | null): boolean {
  return target instanceof Element && target.closest('a') !== null;
}

export function IncidentsTable({ items, language, onOpen }: IncidentsTableProps) {
  const { t } = useTranslation();

  if (items.length === 0) {
    return (
      <p className="incidents-empty" data-testid="incidents-empty">
        {t('incident.list.empty')}
      </p>
    );
  }

  return (
    <table className="table incidents-table" data-testid="incidents-table">
      <caption className="visually-hidden">{t('incident.list.title')}</caption>
      <thead>
        <tr>
          <th scope="col">{t('incident.list.columns.reference')}</th>
          <th scope="col">{t('incident.list.columns.title')}</th>
          <th scope="col">{t('incident.list.columns.status')}</th>
          <th scope="col">{t('incident.list.columns.category')}</th>
          <th scope="col">{t('incident.list.columns.priority')}</th>
          <th scope="col">{t('incident.list.columns.reporter')}</th>
          <th scope="col">{t('incident.list.columns.created')}</th>
          <th scope="col">{t('incident.list.columns.assignee')}</th>
        </tr>
      </thead>
      <tbody>
        {items.map((item, index) => {
          const id = item.id?.trim() ?? '';
          const created = formatIncidentDate(item['created-at'], language);
          const reporter = item['created-by-email']?.trim() ?? '';
          // 007: en la LISTA la señal canónica de asignación es `assigned-to`
          // (Guid | null); `assigned-to-email` serializa `""` tanto si no hay
          // asignado como si el id no resuelve — el fallback traducido cubre
          // ambos casos sin pintar crudo técnico.
          const assignee = item['assigned-to-email']?.trim() ?? '';
          const handleRowClick =
            id === ''
              ? undefined
              : (event: MouseEvent<HTMLTableRowElement>) => {
                  if (!isInteractiveTarget(event.target)) {
                    onOpen(id);
                  }
                };
          return (
            <tr
              key={id !== '' ? id : `row-${String(index)}`}
              data-testid={id !== '' ? `incident-row-${id}` : undefined}
              className={id === '' ? undefined : 'incidents-row--link'}
              onClick={handleRowClick}
            >
              <td className="incidents-ref">{item.reference ?? t('incident.unknownReference')}</td>
              <td>
                {id === '' ? (
                  item.title ?? ''
                ) : (
                  <Link
                    className="incidents-row__title"
                    to={incidentDetailPath(id)}
                    onClick={(event) => {
                      event.stopPropagation();
                    }}
                  >
                    {item.title ?? ''}
                  </Link>
                )}
              </td>
              <td>
                <IncidentStatusBadge status={item.status} />
              </td>
              <td>{item['category-name'] ?? t('incident.unknownCategory')}</td>
              <td>{item['priority-name'] ?? t('incident.unknownPriority')}</td>
              <td>{reporter !== '' ? reporter : t('incident.unknownReporter')}</td>
              <td>{created ?? t('incident.unknownDate')}</td>
              <td
                data-testid={
                  id !== '' ? `incident-assignee-${id}` : undefined
                }
              >
                {assignee !== '' ? assignee : t('incident.assign.unassigned')}
              </td>
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}
