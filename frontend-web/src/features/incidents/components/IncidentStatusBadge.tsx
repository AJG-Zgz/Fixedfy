import { useTranslation } from 'react-i18next';
import { incidentStatusLabelKey } from '../lib/incident-form';

/**
 * Chip de estado de una incidencia (006 solo `Open`; 007 añade transiciones).
 * Ratificación de diseño (T5):
 * - La etiqueta viaja SIEMPRE por `t()` con clave derivada del valor del
 *   contrato (`incident.status.<valor>`); un valor aún no traducido (p. ej. los
 *   estados de 007) cae a `incident.status.unknown` y NUNCA se pinta el literal
 *   técnico en crudo — la autoridad de qué estados existen es del backend.
 * - `data-status` normaliza a minúsculas solo como gancho de estilo (los
 *   badges del design system usan ese convenio, §4 de styles.css); no afecta
 *   a la etiqueta. La señal nunca viaja solo en color (WCAG 1.4.1: el chip
 *   lleva texto).
 */

interface IncidentStatusBadgeProps {
  readonly status: string | undefined;
}

export function IncidentStatusBadge({ status }: IncidentStatusBadgeProps) {
  const { t } = useTranslation();
  const labelKey = incidentStatusLabelKey(status);
  const dataStatus = (status ?? 'unknown').trim().toLowerCase() || 'unknown';
  return (
    <span
      className="status-badge incidents-status"
      data-status={dataStatus}
      data-testid="incident-status-badge"
    >
      {t(labelKey)}
    </span>
  );
}
