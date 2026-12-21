import { z } from 'zod';

/**
 * Lógica pura del ciclo de vida de la incidencia (spec 007 §7, tarea T6 móvil;
 * espejo del diseño de la web §6 y de los tests de dominio T1/T2). Sin React,
 * sin red, sin i18next: solo funciones deterministas testeables. La autoridad
 * SIEMPRE es el backend (matriz D2 en Domain, permisos en Application): este
 * módulo gobierna **exclusivamente el RENDER** (qué botones se muestran) y el
 * mapeo de estados/acciones a claves i18n. Nunca autoriza nada.
 *
 * Contrato (T4/T4c, ya regenerado en `schema.ts`):
 * - El VO `status` viaja PascalCase (`Open`/`InProgress`/`Resolved`/`Closed`).
 * - El `to` de la transición viaja kebab-case EXACTO (`open`/`in-progress`/
 *   `resolved`/`closed`) — máquina D5, `Closed` terminal.
 */

/** Rol efectivo del caller. El catálogo de roles es el de 003. */
export type TicketingRole = 'Reporter' | 'Agent' | 'TenantAdmin';

/**
 * Roles que la app reconoce del claim/`role` del contrato (fail-closed: un
 * valor no listado produce `null` → sin señal de rol).
 */
const KNOWN_ROLES: readonly TicketingRole[] = ['Reporter', 'Agent', 'TenantAdmin'];

/**
 * Normaliza un rol crudo (claim `role`, valor del contrato, etc.) a
 * `TicketingRole`; `null` si no es reconocible (nunca se asume el más
 * privilegiado por defecto: la UI degrada al modo «desconocido», ver `visibleLifecycleActions`).
 */
export function normalizeTicketingRole(raw: string | null | undefined): TicketingRole | null {
  const value = typeof raw === 'string' ? raw.trim() : '';
  return (KNOWN_ROLES as readonly string[]).includes(value)
    ? (value as TicketingRole)
    : null;
}

/** Acciones de transición expuestas por la UI (etiqueta i18n + `to` del cable). */
export type LifecycleAction = 'start' | 'resolve' | 'close' | 'reopen';

/** Arista de transición: `to` kebab-case del contrato + clave i18n del botón. */
export interface LifecycleActionDescriptor {
  readonly action: LifecycleAction;
  /** Valor EXACTO de `to` en `POST /incidents/{id}/transition` (kebab, D5). */
  readonly target: 'in-progress' | 'resolved' | 'closed' | 'open';
  /** Clave i18n `incident.transition.<action>` del rótulo del botón. */
  readonly labelKey: string;
}

const ACTION_DESCRIPTORS: Readonly<Record<LifecycleAction, LifecycleActionDescriptor>> = {
  start: { action: 'start', target: 'in-progress', labelKey: 'incident.transition.start' },
  resolve: { action: 'resolve', target: 'resolved', labelKey: 'incident.transition.resolve' },
  close: { action: 'close', target: 'closed', labelKey: 'incident.transition.close' },
  reopen: { action: 'reopen', target: 'open', labelKey: 'incident.transition.reopen' },
};

/**
 * Aristas válidas por estado actual (máquina D5: `Open→InProgress→Resolved→
 * Closed`, `Resolved→Open` reapertura, `Closed` terminal). Es CONOCIMIENTO
 * PÚBLICO de la máquina (spec §3/§4), no autorización.
 */
const EDGES_BY_STATUS: Readonly<Record<string, readonly LifecycleAction[]>> = {
  Open: ['start'],
  InProgress: ['resolve'],
  Resolved: ['close', 'reopen'],
  Closed: [],
};

/** Aristas que el Reporter PUEDE ejecutar (D2): solo confirmar cierre y reabrir. */
const REPORTER_ACTIONS: ReadonlySet<LifecycleAction> = new Set<LifecycleAction>(['close', 'reopen']);

/**
 * Aristas válidas del estado, SIN filtrar por rol (orden estable para la UI).
 * Un estado no reconocido (hueco del contrato) degrada a vacío: nunca se
 * ofrece una transición inventada.
 */
export function statusTransitionActions(status: string | null | undefined): LifecycleAction[] {
  const value = typeof status === 'string' ? status.trim() : '';
  const edges = EDGES_BY_STATUS[value];
  return edges === undefined ? [] : [...edges];
}

/**
 * True si el rol puede ejecutar esa arista sobre ese estado (matriz D2). Un rol
 * `null` (desconocido, ver limitación móvil) se trata como «no restringir en
 * render»: se muestran las aristas del estado y el backend arbitra con 403. Los
 * roles Agent/TenantAdmin ven todas las aristas; el Reporter solo `close`/
 * `reopen` (desde `Resolved`).
 */
export function canRoleRunAction(
  status: string | null | undefined,
  action: LifecycleAction,
  role: TicketingRole | null,
): boolean {
  if (!statusTransitionActions(status).includes(action)) {
    return false;
  }
  if (role === 'Reporter') {
    return REPORTER_ACTIONS.has(action);
  }
  return true;
}

/**
 * Acciones de transición visibles para (estado, rol). Solo para RENDER. El
 * `null` (rol desconocido) muestra las aristas del estado (Agent-like) porque
 * el móvil no tiene fuente fiable de rol (documentado en `ticketing-context`);
 * la restricción real la impone el backend (403 `TransitionForbidden`).
 */
export function visibleLifecycleActions(
  status: string | null | undefined,
  role: TicketingRole | null,
): LifecycleActionDescriptor[] {
  return statusTransitionActions(status)
    .filter((action) => canRoleRunAction(status, action, role))
    .map((action) => ACTION_DESCRIPTORS[action]);
}

/** Descriptor por acción (para el diálogo de confirmación de la UI). */
export function lifecycleActionDescriptor(action: LifecycleAction): LifecycleActionDescriptor {
  return ACTION_DESCRIPTORS[action];
}

/** `to` kebab del contrato para una acción dada. */
export function transitionTarget(action: LifecycleAction): LifecycleActionDescriptor['target'] {
  return ACTION_DESCRIPTORS[action].target;
}

/**
 * Puede el rol asignar (`Incident:Assign`, US-2)? Reporter → no. Rol
 * desconocido (`null`) → sí en render (degrada a Agent-like); el backend
 * responde 403 al Reporter.
 */
export function canAssignRole(role: TicketingRole | null): boolean {
  return role !== 'Reporter';
}

/**
 * Puede el rol marcar un comentario interno (`Incident:CommentInternal`, D9)?
 * Reporter → no. Rol desconocido (`null`) → sí en render; el backend responde
 * 403 `InternalCommentForbidden` al Reporter que lo intente.
 */
export function canCommentInternalRole(role: TicketingRole | null): boolean {
  return role !== 'Reporter';
}

/**
 * ¿Se muestra el compositor de comentarios? En `Closed` el comentario está
 * bloqueado (D8 → 409); en cualquier otro estado sí (la autoridad es el
 * backend, pero la UI evita ofrecer una acción que siempre falla).
 */
export function canCommentStatus(status: string | null | undefined): boolean {
  const value = typeof status === 'string' ? status.trim() : '';
  return value !== 'Closed';
}

/** Señal canónica «sin asignar» en el DETALLE: `assigned-to-email` es `null`. */
export function isUnassignedDetail(assignedToEmail: string | null | undefined): boolean {
  return assignedToEmail === null || assignedToEmail === undefined;
}

/**
 * Señal «sin asignar» en la LISTA: el backend serializa cadena VACÍA (no
 * `null`) cuando no hay asignado (patrón T4c). Distinto del detalle a propósito;
 * esta helper normaliza ambos para decidir si pintar el asignado.
 */
export function assignedEmailOfList(assignedToEmail: string | null | undefined): string | null {
  const value = typeof assignedToEmail === 'string' ? assignedToEmail.trim() : '';
  return value === '' ? null : value;
}

/** Acciones de auditoría proyectadas en el timeline (D4, spec §3). */
export const TIMELINE_ACTIONS = [
  'IncidentCreated',
  'IncidentStateChanged',
  'IncidentAssigned',
  'IncidentCommented',
] as const;
export type TimelineAction = (typeof TIMELINE_ACTIONS)[number];

/** Clave i18n para la etiqueta de una acción de timeline (fallback `unknown`). */
export function timelineActionLabelKey(action: string | null | undefined): string {
  const value = typeof action === 'string' ? action.trim() : '';
  const known = (TIMELINE_ACTIONS as readonly string[]).includes(value);
  return known ? `incident.timeline.action.${value}` : 'incident.timeline.action.unknown';
}

/**
 * Regla de forma del comentario (spec 007 §4 US-3: `CommentBody` 1..5.000 tras
 * recortar; Markdown almacenado, texto plano seguro en UI). NO autoridad: el
 * backend revalida (400). Mensajes = CLAVES i18n (AGENTS.md §8). Mismo patrón
 * que `incident-form.ts` de 006.
 */
export const INCIDENT_COMMENT_MAX_LENGTH = 5_000;

export const incidentCommentField = z
  .string()
  .min(1, { error: 'incident.comment.empty' })
  .max(INCIDENT_COMMENT_MAX_LENGTH, { error: 'incident.comment.tooLong' })
  .refine((value) => value.trim() !== '', { error: 'incident.comment.empty' });
