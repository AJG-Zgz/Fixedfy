import { useTranslation } from 'react-i18next';
import type { CategoryEntry, PriorityEntry, TaxonomyKind } from '../api/taxonomy-api';
import { formatTaxonomyDate } from '../lib/taxonomy-form';

/**
 * Tabla de taxonomía (spec 005 §6). Decisiones de presentación:
 * - Orden: el que entrega el backend (categorías por `NameKey`, prioridades por
 *   `sort-order`); la UI NO reordena (T4 ya lo arbitra; los empates por nombre
 *   los resuelve el repo).
 * - Estado: la lista es COMPLETA (inactivas incluidas, US-2). La fila inactiva
 *   se distingue por TRES canales redundantes (a11y WCAG 1.4.1: la señal nunca
 *   viaja solo en color): etiqueta «Inactiva», atenuación
 *   `.taxonomy-row--inactive` y `aria-label` de fila.
 * - Sin borrado físico (D2): las acciones son Editar / Desactivar / Reactivar.
 * - El campo de detalle depende del kind: `description` (categorías) o
 *   `sort-order` (prioridades).
 * - Genérica en `T` para que la página conecte callbacks TIPADOS por kind sin
 *   aserciones (el kind discriminator de la fila coincide con el del estado).
 */

interface TaxonomyTableProps<T extends CategoryEntry | PriorityEntry> {
  readonly kind: TaxonomyKind;
  /** Filas tal cual llegan del contrato, en el orden del backend. */
  readonly entries: readonly T[];
  /** Verdadero mientras hay una mutación en curso (congela acciones). */
  readonly busy: boolean;
  /** Idioma activo para el formato de fechas (i18next). */
  readonly language: string;
  readonly emptyKey: string;
  readonly onEdit: (entry: T) => void;
  /** Solicita desactivar (`nextActive=false`) o reactivar (`true`). */
  readonly onToggleActive: (entry: T, nextActive: boolean) => void;
}

export function TaxonomyTable<T extends CategoryEntry | PriorityEntry>({
  kind,
  entries,
  busy,
  language,
  emptyKey,
  onEdit,
  onToggleActive,
}: TaxonomyTableProps<T>) {
  const { t } = useTranslation();
  const isCategory = kind === 'category';

  if (entries.length === 0) {
    return <p className="taxonomy-empty">{t(emptyKey)}</p>;
  }

  return (
    <table className="table taxonomy-table">
      <caption className="visually-hidden">
        {t(isCategory ? 'taxonomy.tabs.categories' : 'taxonomy.tabs.priorities')}
      </caption>
      <thead>
        <tr>
          <th scope="col">{t('taxonomy.columns.name')}</th>
          <th scope="col">
            {isCategory ? t('taxonomy.columns.description') : t('taxonomy.columns.sortOrder')}
          </th>
          <th scope="col">{t('taxonomy.columns.status')}</th>
          <th scope="col">{t('taxonomy.columns.createdAt')}</th>
          <th scope="col">{t('taxonomy.columns.actions')}</th>
        </tr>
      </thead>
      <tbody>
        {entries.map((entry) => {
          const active = entry['is-active'];
          const detail = isCategory
            ? ((entry as CategoryEntry).description ?? '')
            : String((entry as PriorityEntry)['sort-order']);
          return (
            <tr
              key={entry.id}
              data-testid={`taxonomy-row-${entry.id}`}
              className={active ? undefined : 'taxonomy-row--inactive'}
              aria-label={`${entry.name} · ${t(active ? 'taxonomy.status.active' : 'taxonomy.status.inactive')}`}
            >
              <td>{entry.name}</td>
              <td data-testid={`taxonomy-detail-${entry.id}`}>
                {isCategory && detail === '' ? t('taxonomy.noDescription') : detail}
              </td>
              <td>
                <span
                  className="status-badge"
                  data-status={active ? 'active' : 'deactivated'}
                  data-testid={`taxonomy-status-${entry.id}`}
                >
                  {t(active ? 'taxonomy.status.active' : 'taxonomy.status.inactive')}
                </span>
              </td>
              <td>{formatTaxonomyDate(entry['created-at'], language) ?? t('taxonomy.unknownDate')}</td>
              <td>
                <div className="table__actions">
                  <button
                    type="button"
                    className="user-action"
                    disabled={busy}
                    onClick={() => {
                      onEdit(entry);
                    }}
                  >
                    {t('taxonomy.edit.action')}
                  </button>
                  {active ? (
                    <button
                      type="button"
                      className="user-action user-action--danger"
                      disabled={busy}
                      onClick={() => {
                        onToggleActive(entry, false);
                      }}
                    >
                      {t('taxonomy.deactivate.action')}
                    </button>
                  ) : (
                    <button
                      type="button"
                      className="user-action"
                      disabled={busy}
                      onClick={() => {
                        onToggleActive(entry, true);
                      }}
                    >
                      {t('taxonomy.reactivate.action')}
                    </button>
                  )}
                </div>
              </td>
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}
