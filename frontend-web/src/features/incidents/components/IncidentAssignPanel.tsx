import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { incidentErrorKey } from '../api/incidents-errors';
import { useAssignableUsers, useAssignIncident } from '../hooks/use-incidents';
import { isRoleDenial, type IncidentCapabilities } from '../lib/incident-capabilities';
import { formatIncidentDateTime } from '../lib/incident-form';
import { roleLabelKey } from '../../users/components/user-labels';

/**
 * Panel de asignación del detalle (spec 007 §6, US-2).
 *
 * - Señal canónica de asignación en el DETALLE: `assigned-to` (`null` = sin
 *   asignar) y `assigned-to-email` (null SOLO si no hay asignado; cadena vacía
 *   si el id no resuelve dentro del tenant → `incident.assign.unresolved`).
 * - Ya asignada → panel de solo lectura: D7 no admite desasignación/reasignación
 *   en MVP, así que NO se ofrecen acciones (ocultas, no deshabilitadas).
 * - Sin asignar + perfil operador: botón round-robin («Asignar siguiente
 *   (auto)»). El selector MANUAL solo aparece con `canManualAssign` (TenantAdmin
 *   con `User:List`): un Agent no puede leer el directorio y el contrato no
 *   expone endpoint de pool → limitación MVP documentada (auto-assign cubre el
 *   flujo «tomar» del board).
 * - Errores mapeados por código: 409 `AlreadyAssigned` (otro actor tomó la
 *   incidencia; el hook re-invalidó el detalle), 422 `InvalidAssignee` (miembro
 *   fuera del pool aceptado) / `EmptyAgentPool` (tenant sin Agents), 403 de rol
 *   (degrada la vista), 400 XOR (no alcanzable desde la UI — defensivo).
 */

interface IncidentAssignPanelProps {
  readonly incidentId: string;
  readonly assignedTo: string | null | undefined;
  readonly assignedToEmail: string | null | undefined;
  readonly assignedAt: string | null | undefined;
  readonly capabilities: IncidentCapabilities;
  readonly onRoleDenied: () => void;
}

export function IncidentAssignPanel({
  incidentId,
  assignedTo,
  assignedToEmail,
  assignedAt,
  capabilities,
  onRoleDenied,
}: IncidentAssignPanelProps) {
  const { t, i18n } = useTranslation();
  const assign = useAssignIncident();
  const assignableQuery = useAssignableUsers(capabilities.canManualAssign && assignedTo == null);
  const [selectedId, setSelectedId] = useState('');
  const [errorCode, setErrorCode] = useState<string | null>(null);

  const isAssigned = assignedTo !== null && assignedTo !== undefined && assignedTo !== '';
  const email = assignedToEmail?.trim() ?? '';
  const assignedAtText = formatIncidentDateTime(assignedAt, i18n.language);

  const runAssign = async (input: { assigneeId?: string; auto?: boolean }): Promise<void> => {
    setErrorCode(null);
    try {
      await assign.mutateAsync({ id: incidentId, ...input });
      setSelectedId('');
    } catch (cause) {
      const error = toAuthApiError(cause);
      setErrorCode(error.code);
      if (isRoleDenial('assign', error)) {
        onRoleDenied();
      }
    }
  };

  const candidates = assignableQuery.data ?? [];

  return (
    <section
      className="incident-section incident-assign"
      aria-labelledby="incident-assign-heading"
      data-testid="incident-assign-panel"
      aria-busy={assign.isPending}
    >
      <h3 id="incident-assign-heading">{t('incident.assign.heading')}</h3>

      <p data-testid="incident-assign-state">
        {isAssigned ? (
          <>
            {email !== ''
              ? t('incident.assign.assignedTo', { email })
              : t('incident.assign.unresolved')}
            {assignedAtText !== null
              ? ` · ${t('incident.assign.assignedAt', { date: assignedAtText })}`
              : null}
          </>
        ) : (
          t('incident.assign.unassigned')
        )}
      </p>

      {errorCode !== null && (
        <div className="alert alert--danger" role="alert" data-testid="incident-assign-error">
          <p>{t(incidentErrorKey(errorCode))}</p>
        </div>
      )}

      {!isAssigned && capabilities.settled && capabilities.isOperator && (
        <div className="incident-assign__actions">
          <button
            type="button"
            className="btn btn-secondary btn--sm"
            disabled={assign.isPending}
            data-testid="incident-assign-auto"
            onClick={() => void runAssign({ auto: true })}
          >
            {t('incident.assign.auto')}
          </button>

          {capabilities.canManualAssign && (
            <>
              {assignableQuery.isPending && (
                <p className="incidents-loading">{t('common.loading')}</p>
              )}
              {assignableQuery.isError && (
                <div className="alert alert--danger" role="alert">
                  <p>{t(incidentErrorKey(toAuthApiError(assignableQuery.error).code))}</p>
                </div>
              )}
              {!assignableQuery.isPending && !assignableQuery.isError && candidates.length > 0 && (
                <span className="incident-assign__manual">
                  <label htmlFor="incident-assignee" className="visually-hidden">
                    {t('incident.assign.manualLabel')}
                  </label>
                  <select
                    id="incident-assignee"
                    className="select"
                    value={selectedId}
                    disabled={assign.isPending}
                    onChange={(event) => {
                      setSelectedId(event.target.value);
                    }}
                  >
                    <option value="">{t('incident.assign.manualPlaceholder')}</option>
                    {candidates.map((candidate) => (
                      <option key={candidate.id} value={candidate.id}>
                        {candidate.email} · {t(roleLabelKey(candidate.role))}
                      </option>
                    ))}
                  </select>
                  <button
                    type="button"
                    className="btn btn-primary btn--sm"
                    disabled={assign.isPending || selectedId === ''}
                    data-testid="incident-assign-apply"
                    onClick={() => void runAssign({ assigneeId: selectedId })}
                  >
                    {t('incident.assign.apply')}
                  </button>
                </span>
              )}
              {!assignableQuery.isPending &&
                !assignableQuery.isError &&
                candidates.length === 0 && (
                  <p className="field__hint">{t('incident.assign.noCandidates')}</p>
                )}
            </>
          )}
        </div>
      )}
    </section>
  );
}
