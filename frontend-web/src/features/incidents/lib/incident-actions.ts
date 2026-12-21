import { normalizeIncidentStatus, type IncidentStatusValue } from './incident-form';

/**
 * Réplica de presentación de la máquina de estados D5 y la matriz de roles D2
 * (spec 007 §2/§3, OpenSpec «Transiciones de estado con matriz de roles»): SOLO
 * condiciona el RENDER de las acciones de la UI — JAMÁS autoriza. La autoridad
 * es el backend por petición: la matriz D2 vive en Domain/Application (403
 * `TransitionForbidden`), la D5 y la carrera paralela en el guard de estado
 * (409 `InvalidTransition`) y el bloqueo de comentarios en `Closed` (D8).
 *
 * Aristas (D5, `Closed` terminal):
 * - `Open → in-progress`         — solo operador (Agent/TenantAdmin)
 * - `InProgress → resolved`      — solo operador
 * - `Resolved → closed`          — todos los members (el Reporter confirma el
 *   cierre, D2; por eso la arista NO es `operatorOnly`)
 * - `Resolved → open` (reabrir)  — todos los members (D1/D2)
 *
 * Estado desconocido → sin acciones (fail-closed, como `CanTransitionTo`).
 */

/** Valores del campo `to` del contrato (kebab-case exacto del body). */
export const INCIDENT_TRANSITION_TARGETS = ['open', 'in-progress', 'resolved', 'closed'] as const;
export type IncidentTransitionTarget = (typeof INCIDENT_TRANSITION_TARGETS)[number];

export function isIncidentTransitionTarget(value: string): value is IncidentTransitionTarget {
  return (INCIDENT_TRANSITION_TARGETS as readonly string[]).includes(value);
}

export interface IncidentTransitionAction {
  readonly target: IncidentTransitionTarget;
  /** Clave i18n de la etiqueta (el texto crudo del contrato nunca se pinta). */
  readonly labelKey: string;
  /**
   * Decisión T5: la ÚNICA acción con confirmación inline es `closed`, porque
   * `Closed` es terminal en MVP (D5/D7: no hay reapertura desde Closed) y es la
   * única pérdida irreversible del panel. `start`/`resolve`/`reopen` aplican de
   * inmediato: todas siguen teniendo aristas de salida hacia un estado útil.
   */
  readonly requiresConfirmation: boolean;
}

interface TransitionEdge {
  readonly to: IncidentTransitionTarget;
  /** `true` → la arista exige perfil operador (Agent/TenantAdmin, D2). */
  readonly operatorOnly: boolean;
}

const MACHINE: Readonly<Record<IncidentStatusValue, readonly TransitionEdge[]>> = {
  Open: [{ to: 'in-progress', operatorOnly: true }],
  InProgress: [{ to: 'resolved', operatorOnly: true }],
  Resolved: [
    { to: 'closed', operatorOnly: false },
    { to: 'open', operatorOnly: false },
  ],
  Closed: [],
};

const ACTION_LABEL_KEYS: Readonly<Record<IncidentTransitionTarget, string>> = {
  open: 'incident.transition.reopen',
  'in-progress': 'incident.transition.start',
  resolved: 'incident.transition.resolve',
  closed: 'incident.transition.close',
};

/**
 * Acciones de transición visibles para el estado actual según el perfil
 * OBSERVADO de la UI (`isOperator`: Agent/TenantAdmin presuntivo o confirmado;
 * ver `useIncidentCapabilities`). Réplica exacta de la matriz de arriba.
 */
export function visibleIncidentTransitions(
  status: string | undefined,
  isOperator: boolean,
): readonly IncidentTransitionAction[] {
  const current = normalizeIncidentStatus(status);
  if (current === null) {
    return [];
  }
  return MACHINE[current]
    .filter((edge) => !edge.operatorOnly || isOperator)
    .map((edge) => ({
      target: edge.to,
      labelKey: ACTION_LABEL_KEYS[edge.to],
      requiresConfirmation: edge.to === 'closed',
    }));
}

/**
 * D8: comentar solo tiene sentido fuera de `Closed` (allí el backend responde
 * 409 `InvalidTransition`). Estado desconocido → no se ofrece el formulario
 * (fail-closed de render; la autoridad sigue siendo el 409).
 */
export function canCommentIncident(status: string | undefined): boolean {
  const current = normalizeIncidentStatus(status);
  return current !== null && current !== 'Closed';
}

/**
 * Acciones de auditoría proyectadas en el timeline (spec 007 §3/D4). El
 * `summary` es texto estructurado del backend y se pinta PLANO; la acción se
 * etiqueta por clave i18n con fallback `action.unknown` (sin oráculo ni texto
 * técnico en crudo).
 */
export const INCIDENT_TIMELINE_ACTIONS = [
  'IncidentCreated',
  'IncidentStateChanged',
  'IncidentAssigned',
  'IncidentCommented',
] as const;

export function timelineActionLabelKey(action: string | undefined): string {
  const value = action?.trim() ?? '';
  return (INCIDENT_TIMELINE_ACTIONS as readonly string[]).includes(value)
    ? `incident.timeline.action.${value}`
    : 'incident.timeline.action.unknown';
}
