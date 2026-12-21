import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toAuthApiError } from '../../auth/api/auth-errors';
import { incidentErrorKey } from '../api/incidents-errors';
import { useTransitionIncident } from '../hooks/use-incidents';
import { isRoleDenial, type IncidentCapabilities } from '../lib/incident-capabilities';
import { visibleIncidentTransitions, type IncidentTransitionAction } from '../lib/incident-actions';

/**
 * Barra de acciones de transición del detalle (spec 007 §6, US-1).
 *
 * - Render condiciona, NO autoriza: las aristas visibles salen de la réplica de
 *   la máquina D5 + matriz D2 (`visibleIncidentTransitions`) sobre el perfil
 *   observable (`IncidentCapabilities`); el backend deniega lo que la UI no pudo
 *   observar (Reporter sobre arista de operador → 403 `TransitionForbidden`, que
 *   además degrada la vista a Reporter vía `onRoleDenied`).
 * - Confirmación SOLO en `closed` (decisión T5: `Closed` es terminal — D5/D7 — y
 *   es la única acción sin vuelta atrás del panel; el resto aplica directo).
 * - Botones INHABILITADOS solo mientras la mutación viaja (`aria-busy`); las
 *   acciones que no aplican se OCULTAN (nunca deshabilitadas).
 * - Errores traducidos por código (`incident.errors.*`); 409 re-sincroniza el
 *   detalle desde el hook (estado real ≠ el que veía la página).
 */

interface IncidentActionBarProps {
  readonly incidentId: string;
  readonly status: string | undefined;
  readonly capabilities: IncidentCapabilities;
  /** 403 `TransitionForbidden` observado: degrada la vista de la sesión. */
  readonly onRoleDenied: () => void;
}

export function IncidentActionBar({
  incidentId,
  status,
  capabilities,
  onRoleDenied,
}: IncidentActionBarProps) {
  const { t } = useTranslation();
  const transition = useTransitionIncident();
  const [confirming, setConfirming] = useState<IncidentTransitionAction | null>(null);
  const [errorCode, setErrorCode] = useState<string | null>(null);

  if (!capabilities.settled) {
    // Sondeo de rol sin resolver: sin affordances mutantes (fail-closed de render).
    return null;
  }

  const actions = visibleIncidentTransitions(status, capabilities.isOperator);
  if (actions.length === 0 && errorCode === null) {
    // `Closed` (terminal) o estado desconocido: la incidencia no ofrece transiciones.
    // Si hay un error activo la sección SE MANTIENE (con el downgrade el backend
    // ya denegó: el usuario necesita ver el porqué antes de que los botones
    // desaparezcan — UX, nunca control de autorización).
    return null;
  }

  const busy = transition.isPending;

  const run = async (action: IncidentTransitionAction): Promise<void> => {
    setErrorCode(null);
    setConfirming(null);
    try {
      await transition.mutateAsync({ id: incidentId, to: action.target });
    } catch (cause) {
      const error = toAuthApiError(cause);
      setErrorCode(error.code);
      if (isRoleDenial('transition', error)) {
        onRoleDenied();
      }
    }
  };

  return (
    <section
      className="incident-section incident-actions"
      aria-labelledby="incident-actions-heading"
      data-testid="incident-action-bar"
      aria-busy={busy}
    >
      <h3 id="incident-actions-heading">{t('incident.transition.heading')}</h3>

      {errorCode !== null && (
        <div className="alert alert--danger" role="alert" data-testid="incident-actions-error">
          <p>{t(incidentErrorKey(errorCode))}</p>
        </div>
      )}

      <div className="incident-actions__buttons">
        {actions.map((action) =>
          action.requiresConfirmation && confirming?.target !== action.target ? (
            <button
              key={action.target}
              type="button"
              className="btn btn-secondary btn--sm"
              disabled={busy}
              onClick={() => {
                setErrorCode(null);
                setConfirming(action);
              }}
            >
              {t(action.labelKey)}
            </button>
          ) : action.requiresConfirmation ? (
            <span
              key={action.target}
              className="incident-action-confirm"
              role="group"
              aria-label={t(action.labelKey)}
              data-testid="incident-action-confirm"
            >
              <span>{t('incident.transition.closeConfirm')}</span>
              <button
                type="button"
                className="btn btn-primary btn--sm"
                disabled={busy}
                onClick={() => void run(action)}
              >
                {t('incident.transition.confirm')}
              </button>
              <button
                type="button"
                className="btn btn-secondary btn--sm"
                disabled={busy}
                onClick={() => {
                  setConfirming(null);
                }}
              >
                {t('incident.transition.cancel')}
              </button>
            </span>
          ) : (
            <button
              key={action.target}
              type="button"
              className="btn btn-secondary btn--sm"
              disabled={busy}
              onClick={() => void run(action)}
            >
              {t(action.labelKey)}
            </button>
          ),
        )}
      </div>
    </section>
  );
}
