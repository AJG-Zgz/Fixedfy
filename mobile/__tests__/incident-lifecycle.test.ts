/**
 * Spec 007 §7 (T6 móvil) — tests de la lógica PURA del ciclo de vida
 * (`incident-lifecycle.ts`): matriz de transiciones por estado (D5) y por rol
 * (D2, solo para RENDER), capacidades de asignación/comentario interno (D9),
 * señales de «sin asignar» (detalle `null` vs lista `""`), etiquetas i18n del
 * timeline y schema del comentario (1..5.000, mensajes = claves i18n). Espejo
 * de las reglas de Domain (autoridad real: el backend).
 */
import {
  assignedEmailOfList,
  canAssignRole,
  canCommentInternalRole,
  canCommentStatus,
  canRoleRunAction,
  incidentCommentField,
  INCIDENT_COMMENT_MAX_LENGTH,
  isUnassignedDetail,
  normalizeTicketingRole,
  statusTransitionActions,
  timelineActionLabelKey,
  transitionTarget,
  visibleLifecycleActions,
} from '@/features/ticketing/incident-lifecycle';

describe('normalizeTicketingRole (claim → rol, fail-closed)', () => {
  it.each(['Reporter', 'Agent', 'TenantAdmin'] as const)('rol conocido %p se conserva', (role) => {
    expect(normalizeTicketingRole(role)).toBe(role);
  });

  it.each([undefined, null, '', '  ', 'root', 'admin'])(
    'valor %p no reconocible → null (nunca asume el más privilegiado)',
    (raw) => {
      expect(normalizeTicketingRole(raw)).toBeNull();
    },
  );

  it('recorta antes de comparar', () => {
    expect(normalizeTicketingRole('  Agent ')).toBe('Agent');
  });
});

describe('máquina D5: aristas válidas por estado (conocimiento público)', () => {
  it('Open → start; InProgress → resolve; Resolved → close+reopen; Closed → [] (terminal)', () => {
    expect(statusTransitionActions('Open')).toEqual(['start']);
    expect(statusTransitionActions('InProgress')).toEqual(['resolve']);
    expect(statusTransitionActions('Resolved')).toEqual(['close', 'reopen']);
    expect(statusTransitionActions('Closed')).toEqual([]);
  });

  it.each([undefined, null, '', 'Reopened', ' open '])(
    'estado %p no reconocido → sin aristas (no inventa transiciones)',
    (status) => {
      expect(statusTransitionActions(status)).toEqual([]);
    },
  );

  it('targets kebab EXACTOS del contrato', () => {
    expect(transitionTarget('start')).toBe('in-progress');
    expect(transitionTarget('resolve')).toBe('resolved');
    expect(transitionTarget('close')).toBe('closed');
    expect(transitionTarget('reopen')).toBe('open');
  });
});

describe('matriz D2 por rol (solo RENDER; la autoridad es el backend)', () => {
  it('Agent ve todas las aristas válidas del estado', () => {
    expect(visibleLifecycleActions('Open', 'Agent').map((a) => a.action)).toEqual(['start']);
    expect(visibleLifecycleActions('Resolved', 'Agent').map((a) => a.action)).toEqual([
      'close',
      'reopen',
    ]);
  });

  it('TenantAdmin = Agent en el render de transiciones', () => {
    expect(visibleLifecycleActions('InProgress', 'TenantAdmin').map((a) => a.action)).toEqual([
      'resolve',
    ]);
  });

  it('Reporter SOLO close/reopen desde Resolved; nada en Open/InProgress', () => {
    expect(visibleLifecycleActions('Open', 'Reporter')).toEqual([]);
    expect(visibleLifecycleActions('InProgress', 'Reporter')).toEqual([]);
    expect(visibleLifecycleActions('Resolved', 'Reporter').map((a) => a.action)).toEqual([
      'close',
      'reopen',
    ]);
    expect(visibleLifecycleActions('Closed', 'Reporter')).toEqual([]);
  });

  it('Rol desconocido (null) degrada a Agent-like en render (mostrar aristas del estado)', () => {
    expect(visibleLifecycleActions('Open', null).map((a) => a.action)).toEqual(['start']);
    expect(visibleLifecycleActions('Resolved', null).map((a) => a.action)).toEqual([
      'close',
      'reopen',
    ]);
  });

  it('canRoleRunAction rechaza aristas fuera del estado aunque el rol pueda', () => {
    expect(canRoleRunAction('Open', 'close', 'Agent')).toBe(false);
    expect(canRoleRunAction('Open', 'start', 'Agent')).toBe(true);
    expect(canRoleRunAction('Open', 'start', 'Reporter')).toBe(false);
    expect(canRoleRunAction('Resolved', 'close', 'Reporter')).toBe(true);
  });
});

describe('capacidades de asignación y comentario interno (D9)', () => {
  it('canAssignRole: Agent/Admin sí; Reporter no; null (desconocido) degrada a sí (render)', () => {
    expect(canAssignRole('Agent')).toBe(true);
    expect(canAssignRole('TenantAdmin')).toBe(true);
    expect(canAssignRole('Reporter')).toBe(false);
    expect(canAssignRole(null)).toBe(true);
  });

  it('canCommentInternalRole: mismo criterio que assign', () => {
    expect(canCommentInternalRole('Agent')).toBe(true);
    expect(canCommentInternalRole('Reporter')).toBe(false);
    expect(canCommentInternalRole(null)).toBe(true);
  });

  it('canCommentStatus: bloqueado solo en Closed (D8)', () => {
    expect(canCommentStatus('Open')).toBe(true);
    expect(canCommentStatus('InProgress')).toBe(true);
    expect(canCommentStatus('Resolved')).toBe(true);
    expect(canCommentStatus('Closed')).toBe(false);
  });
});

describe('señal de «sin asignar» (detalle null canónico vs lista "")', () => {
  it('detalle: null/undefined = sin asignar; "" o email = hay asignado', () => {
    expect(isUnassignedDetail(null)).toBe(true);
    expect(isUnassignedDetail(undefined)).toBe(true);
    expect(isUnassignedDetail('')).toBe(false);
    expect(isUnassignedDetail('agent@fixedfy.test')).toBe(false);
  });

  it('lista: ""/null/undefined = sin email; si no, el email', () => {
    expect(assignedEmailOfList('')).toBeNull();
    expect(assignedEmailOfList(null)).toBeNull();
    expect(assignedEmailOfList(undefined)).toBeNull();
    expect(assignedEmailOfList('  ')).toBeNull();
    expect(assignedEmailOfList('agent@fixedfy.test')).toBe('agent@fixedfy.test');
  });
});

describe('timeline: clave i18n por acción (D4)', () => {
  it.each([
    ['IncidentCreated', 'incident.timeline.action.IncidentCreated'],
    ['IncidentStateChanged', 'incident.timeline.action.IncidentStateChanged'],
    ['IncidentAssigned', 'incident.timeline.action.IncidentAssigned'],
    ['IncidentCommented', 'incident.timeline.action.IncidentCommented'],
  ] as const)('%p → %p', (action, expected) => {
    expect(timelineActionLabelKey(action)).toBe(expected);
  });

  it.each([undefined, null, '', 'IncidentDeleted', 'incidentCreated'])(
    'acción %p no proyectada → action.unknown (nunca crudo)',
    (action) => {
      expect(timelineActionLabelKey(action)).toBe('incident.timeline.action.unknown');
    },
  );
});

describe('incidentCommentField: forma del comentario (1..5.000, mensajes i18n)', () => {
  it('constante = regla del VO CommentBody', () => {
    expect(INCIDENT_COMMENT_MAX_LENGTH).toBe(5_000);
  });

  it.each(['', '   ', '\n\t'] as const)('vacío/todo espacios %p → comment.empty', (value) => {
    const result = incidentCommentField.safeParse(value);
    expect(result.success).toBe(false);
    expect(result.error?.issues[0]?.message).toBe('incident.comment.empty');
  });

  it('5.001 → comment.tooLong (clave i18n, no texto); 5.000 justos → válido', () => {
    expect(incidentCommentField.safeParse('x'.repeat(5_001)).success).toBe(false);
    expect(
      incidentCommentField.safeParse('x'.repeat(5_001)).error?.issues[0]?.message,
    ).toBe('incident.comment.tooLong');
    expect(incidentCommentField.safeParse('x'.repeat(5_000)).success).toBe(true);
  });

  it('texto normal → válido y conserva el crudo (sin trim de output)', () => {
    const raw = '  revisado el equipo\n**negrita**  ';
    const result = incidentCommentField.safeParse(raw);
    expect(result.success).toBe(true);
    expect(result.success && result.data).toBe(raw);
  });
});
