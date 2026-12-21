import { describe, expect, it } from 'vitest';
import { AuthApiError } from '../features/auth/api/auth-errors';
import {
  canCommentIncident,
  isIncidentTransitionTarget,
  timelineActionLabelKey,
  visibleIncidentTransitions,
} from '../features/incidents/lib/incident-actions';
import {
  isRoleDenial,
  useOperatorDenialStore,
} from '../features/incidents/lib/incident-capabilities';
import {
  incidentStatusLabelKey,
  normalizeIncidentStatus,
} from '../features/incidents/lib/incident-form';

/**
 * Unit de la réplica web de la máquina D5 + matriz D2 (spec 007 §2/§6) y de la
 * normalización/etiquetas de estado (T5). Son funciones PURAS de presentación:
 * condicionan render, nunca autorizan — la autoridad (403 `TransitionForbidden`,
 * 409 `InvalidTransition`, D8/D9) es del backend; aquí se verifica que la UI
 * replica exactamente las aristas y visibilidades de la matriz.
 */

describe('normalizeIncidentStatus — serializaciones del contrato', () => {
  it('acepta el literal del VO (fixture canónico: Pascal en responses)', () => {
    expect(normalizeIncidentStatus('Open')).toBe('Open');
    expect(normalizeIncidentStatus('InProgress')).toBe('InProgress');
    expect(normalizeIncidentStatus('Resolved')).toBe('Resolved');
    expect(normalizeIncidentStatus('Closed')).toBe('Closed');
  });

  it('tolera kebab/minúsculas/espacios (spec ilustrativa pedía kebab; ambos son legibles)', () => {
    expect(normalizeIncidentStatus('open')).toBe('Open');
    expect(normalizeIncidentStatus('in-progress')).toBe('InProgress');
    expect(normalizeIncidentStatus(' IN PROGRESS ')).toBe('InProgress');
    expect(normalizeIncidentStatus('resolved')).toBe('Resolved');
    expect(normalizeIncidentStatus('CLOSED')).toBe('Closed');
  });

  it('rechaza valores fuera de la máquina (fail-closed, sin estados de 009+ inventados)', () => {
    expect(normalizeIncidentStatus('Reopened')).toBeNull();
    expect(normalizeIncidentStatus('')).toBeNull();
    expect(normalizeIncidentStatus(undefined)).toBeNull();
  });
});

describe('incidentStatusLabelKey — chip i18n extendido (007)', () => {
  it('deriva la clave del valor normalizado (nunca el crudo técnico)', () => {
    expect(incidentStatusLabelKey('InProgress')).toBe('incident.status.InProgress');
    expect(incidentStatusLabelKey('in-progress')).toBe('incident.status.InProgress');
    expect(incidentStatusLabelKey('Closed')).toBe('incident.status.Closed');
  });

  it('estado desconocido → incident.status.unknown', () => {
    expect(incidentStatusLabelKey('Suspended')).toBe('incident.status.unknown');
    expect(incidentStatusLabelKey(undefined)).toBe('incident.status.unknown');
  });
});

describe('visibleIncidentTransitions — máquina D5 con matriz D2', () => {
  const targets = (status: string | undefined, isOperator: boolean) =>
    visibleIncidentTransitions(status, isOperator).map((action) => action.target);

  it('Open: solo operador ve la arista de trabajo; Reporter no ve acciones', () => {
    expect(targets('Open', true)).toEqual(['in-progress']);
    expect(targets('Open', false)).toEqual([]);
  });

  it('InProgress: resolver es arista de operador; Reporter no ve acciones', () => {
    expect(targets('InProgress', true)).toEqual(['resolved']);
    expect(targets('InProgress', false)).toEqual([]);
  });

  it('Resolved: TODOS los members confirman cierre (D2) y reabren (D1); orden cerrado→abierto', () => {
    expect(targets('Resolved', true)).toEqual(['closed', 'open']);
    expect(targets('Resolved', false)).toEqual(['closed', 'open']);
  });

  it('Closed es terminal (D5): ninguna acción, ni para el operador', () => {
    expect(targets('Closed', true)).toEqual([]);
    expect(targets('Closed', false)).toEqual([]);
  });

  it('estado desconocido → sin aristas (fail-closed como CanTransitionTo)', () => {
    expect(targets('Reopened', true)).toEqual([]);
    expect(targets(undefined, true)).toEqual([]);
  });

  it('etiquetas i18n por acción y confirmación SOLO en closed (decisión T5)', () => {
    const actions = visibleIncidentTransitions('Resolved', true);
    expect(actions.map((action) => action.labelKey)).toEqual([
      'incident.transition.close',
      'incident.transition.reopen',
    ]);
    expect(actions.map((action) => action.requiresConfirmation)).toEqual([true, false]);
    const start = visibleIncidentTransitions('Open', true)[0];
    expect(start?.labelKey).toBe('incident.transition.start');
    expect(start?.requiresConfirmation).toBe(false);
    expect(visibleIncidentTransitions('InProgress', true)[0]?.requiresConfirmation).toBe(false);
  });
});

describe('canCommentIncident — D8 (comentarios bloqueados en Closed)', () => {
  it('abierto/en curso/resuelta comentan; closed y desconocido no', () => {
    expect(canCommentIncident('Open')).toBe(true);
    expect(canCommentIncident('in-progress')).toBe(true);
    expect(canCommentIncident('Resolved')).toBe(true);
    expect(canCommentIncident('Closed')).toBe(false);
    expect(canCommentIncident('Reopened')).toBe(false);
    expect(canCommentIncident(undefined)).toBe(false);
  });
});

describe('timelineActionLabelKey — proyección D4 etiquetada (sin crudo técnico)', () => {
  it('las cuatro acciones del contrato tienen clave propia', () => {
    expect(timelineActionLabelKey('IncidentCreated')).toBe('incident.timeline.action.IncidentCreated');
    expect(timelineActionLabelKey('IncidentStateChanged')).toBe('incident.timeline.action.IncidentStateChanged');
    expect(timelineActionLabelKey('IncidentAssigned')).toBe('incident.timeline.action.IncidentAssigned');
    expect(timelineActionLabelKey('IncidentCommented')).toBe('incident.timeline.action.IncidentCommented');
  });

  it('acción desconocida/ausente → fallback unknown', () => {
    expect(timelineActionLabelKey('IncidentDeleted')).toBe('incident.timeline.action.unknown');
    expect(timelineActionLabelKey('')).toBe('incident.timeline.action.unknown');
    expect(timelineActionLabelKey(undefined)).toBe('incident.timeline.action.unknown');
  });
});

describe('isIncidentTransitionTarget — catálogo kebab del body', () => {
  it('solo los cuatro valores del contrato', () => {
    expect(isIncidentTransitionTarget('open')).toBe(true);
    expect(isIncidentTransitionTarget('in-progress')).toBe(true);
    expect(isIncidentTransitionTarget('resolved')).toBe(true);
    expect(isIncidentTransitionTarget('closed')).toBe(true);
    expect(isIncidentTransitionTarget('InProgress')).toBe(false);
    expect(isIncidentTransitionTarget('wont-fix')).toBe(false);
  });
});

describe('isRoleDenial — códigos que degradan la vista (convergencia D2)', () => {
  const denied = (code: string) => new AuthApiError({ code, status: 403 });
  const conflict = new AuthApiError({ code: 'InvalidTransition', status: 409 });

  it('transition: SOLO TransitionForbidden informa del rol (el gate del endpoint es member)', () => {
    expect(isRoleDenial('transition', denied('TransitionForbidden'))).toBe(true);
    expect(isRoleDenial('transition', denied('Forbidden'))).toBe(false);
    expect(isRoleDenial('transition', denied('TwoFactorRequired'))).toBe(false);
  });

  it('assign: AssignForbidden o Forbidden de política (Reporter carece de Incident:Assign)', () => {
    expect(isRoleDenial('assign', denied('AssignForbidden'))).toBe(true);
    expect(isRoleDenial('assign', denied('Forbidden'))).toBe(true);
  });

  it('comment: solo InternalCommentForbidden (D9); Forbidden genérico no indica rol', () => {
    expect(isRoleDenial('comment', denied('InternalCommentForbidden'))).toBe(true);
    expect(isRoleDenial('comment', denied('Forbidden'))).toBe(false);
  });

  it('un no-403 nunca degrada (409 de carrera, p. ej.)', () => {
    expect(isRoleDenial('transition', conflict)).toBe(false);
    expect(isRoleDenial('assign', conflict)).toBe(false);
    expect(isRoleDenial('comment', conflict)).toBe(false);
  });
});

describe('useOperatorDenialStore — denegación observada anclada a la sesión', () => {
  it('deny fija sesión + denegación; una sesión nueva reancla sin arrastrar la anterior', () => {
    useOperatorDenialStore.setState({ sessionId: null, denied: false });
    useOperatorDenialStore.getState().deny('sess-a');
    expect(useOperatorDenialStore.getState()).toMatchObject({ sessionId: 'sess-a', denied: true });
    useOperatorDenialStore.getState().deny('sess-a');
    expect(useOperatorDenialStore.getState().denied).toBe(true);
    useOperatorDenialStore.getState().deny('sess-b');
    expect(useOperatorDenialStore.getState()).toMatchObject({ sessionId: 'sess-b', denied: true });
    useOperatorDenialStore.setState({ sessionId: null, denied: false });
  });
});
