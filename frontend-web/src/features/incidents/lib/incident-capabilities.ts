import { create } from 'zustand';
import type { AuthApiError } from '../../auth/api/auth-errors';

/**
 * Capacidades OBSERVABLES del caller para el ciclo de vida (spec 007 §6; OpenSpec
 * «Web y móvil…»).
 *
 * LIMITACIÓN ESTRUCTURAL (documentada, heredada de 003 D5 y del patrón D-T5-1 de
 * 005): el JWT NO lleva rol ni permisos (`sub`, `tenant_id`, `tenant_slug`), no
 * existe endpoint `/me` con permisos y las lecturas de 007 son deliberadamente
 * sin oráculo (los internos filtrados se omiten igual que si no existieran). La
 * única fuente client-side usable es el SONDEO de `GET /users` (permiso
 * `User:List`, exclusivo de TenantAdmin):
 * - 200 → TenantAdmin confirmado → vista completa (incl. selector manual).
 * - 403 → Agent o Reporter, INDISTINGUIBLE por lectura. Presunción: operador
 *   (Agent) — ocultar las aristas de operador a los Agents rompería el flujo
 *   central de 007 («el Agent toma, trabaja y resuelve»); el backend deniega al
 *   Reporter con 403 específico y la UI APPRENDE: tras observar un 403 de rol
 *   (`TransitionForbidden`/`AssignForbidden`/`InternalCommentForbidden`) guarda
 *   la denegación para la sesión y pasa a vista Reporter (solo aristas de
 *   `Resolved`, comentario público, sin interno). Es convergencia de UX, nunca
 *   control de autorización (baseline: los controles visuales no autorizan).
 * - Pendiente u otro error → `settled: false`: la barra de acciones y el panel
 *   de asignación NO se renderizan (fail-closed de render; la lectura del
 *   detalle sigue intacta).
 */
export interface IncidentCapabilities {
  /** El sondeo de admin resolvió (200 o 403 `Forbidden`). */
  readonly settled: boolean;
  /** `true` solo con 200 confirmado del probe `GET /users`. */
  readonly isOrgAdmin: boolean;
  /** Perfil operador (aristas de operador, auto-assign, marca interno). */
  readonly isOperator: boolean;
  /** Selector manual: hace falta el directorio (`User:List` = TenantAdmin). */
  readonly canManualAssign: boolean;
}

/** Mutaciones del ciclo de vida cuyo 403 revela rol (no gates ni permisos ajenos). */
export type LifecycleMutation = 'transition' | 'assign' | 'comment';

/**
 * ¿El error deniega POR ROL (matriz D2 / permisos de 007) y debe downgrade a
 * vista Reporter? Se usan SOLO los códigos específicos del contrato de T4:
 * - transition: `TransitionForbidden` (el gate del endpoint es member, así que
 *   un 403 genérico aquí es un gate heredado — no informa del rol).
 * - assign: `AssignForbidden` o `Forbidden` (política `Incident:Assign`: el
 *   único rol sin el permiso es Reporter).
 * - comment: `InternalCommentForbidden` (D9; `Incident:Comment` sí lo tiene el
 *   Reporter, así que `Forbidden` en comments no indica rol).
 */
export function isRoleDenial(mutation: LifecycleMutation, error: AuthApiError): boolean {
  if (error.status !== 403) {
    return false;
  }
  switch (mutation) {
    case 'transition':
      return error.code === 'TransitionForbidden';
    case 'assign':
      return error.code === 'AssignForbidden' || error.code === 'Forbidden';
    case 'comment':
      return error.code === 'InternalCommentForbidden';
  }
}

interface OperatorDenialState {
  /** Sesión a la que pertenece la denegación (memoria efímera, nunca Web Storage). */
  readonly sessionId: string | null;
  readonly denied: boolean;
  deny: (sessionId: string) => void;
}

/**
 * Denegación de rol OBSERVADA en la sesión actual (403 de matriz D2/permiso
 * 007). Vive solo en memoria y queda anclada a `sessionId`: una sesión nueva
 * (login/arranque) arranca sin denegación, igual que el caché de React Query.
 */
export const useOperatorDenialStore = create<OperatorDenialState>()((set, get) => ({
  sessionId: null,
  denied: false,
  deny: (sessionId) => {
    set(get().sessionId === sessionId ? { denied: true } : { sessionId, denied: true });
  },
}));
