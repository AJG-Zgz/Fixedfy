import { useTranslation } from 'react-i18next';
import type { IncidentTimelineEntry } from '../api/incidents-api';
import { timelineActionLabelKey } from '../lib/incident-actions';
import { formatIncidentDateTime } from '../lib/incident-form';

/**
 * Timeline del detalle (spec 007 §6, US-4; proyección read-only del AuditLog,
 * D4: ≤50 entradas DESC ya ordenadas por el backend — la UI NO reordena ni
 * filtra). Los internos están FILTRADOS por permiso en la lectura (D9): si una
 * entrada no está, es que no existe o no es visible para el caller (mismo
 * cuerpo, sin oráculo).
 *
 * Render plano (seguridad): `summary` es TEXTO ESTRUCTURADO del backend y se
 * pinta tal cual — interpolación JSX, cero `dangerouslySetInnerHTML`, cero
 * Markdown. Las acciones desconocidas caen a `incident.timeline.action.unknown`
 * (nunca el literal técnico en crudo sin traducir… sí se pinta la clave
 * traducida; el valor crudo no viaja al DOM como etiqueta).
 */

interface IncidentTimelineProps {
  readonly entries: readonly IncidentTimelineEntry[] | undefined;
}

export function IncidentTimeline({ entries }: IncidentTimelineProps) {
  const { t, i18n } = useTranslation();
  const items = entries ?? [];

  return (
    <section
      className="incident-section incident-timeline"
      aria-labelledby="incident-timeline-heading"
      data-testid="incident-timeline"
    >
      <h3 id="incident-timeline-heading">{t('incident.timeline.heading')}</h3>

      {items.length === 0 ? (
        <p className="incident-timeline__empty" data-testid="incident-timeline-empty">
          {t('incident.timeline.empty')}
        </p>
      ) : (
        <ol className="incident-timeline__list" data-testid="incident-timeline-list">
          {items.map((entry, index) => {
            const actor = entry['actor-email']?.trim() ?? '';
            const at = formatIncidentDateTime(entry.at, i18n.language);
            return (
              <li
                key={`${entry.at ?? 'entry'}-${String(index)}`}
                className="incident-timeline__entry"
                data-testid={
                  entry.action !== undefined && entry.action !== ''
                    ? `incident-timeline-entry-${entry.action}`
                    : undefined
                }
              >
                <span className="incident-timeline__time">{at ?? t('incident.unknownDate')}</span>
                <span className="incident-timeline__action">{t(timelineActionLabelKey(entry.action))}</span>
                <span className="incident-timeline__actor">
                  {actor !== '' ? actor : t('incident.timeline.unknownActor')}
                </span>
                {/* Summary del backend: texto plano, nunca HTML. */}
                <span className="incident-timeline__summary">{entry.summary ?? ''}</span>
              </li>
            );
          })}
        </ol>
      )}
    </section>
  );
}
