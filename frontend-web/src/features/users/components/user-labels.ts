import { MEMBER_STATUSES, USER_ROLES, type UserListItem } from '../api/users-api';

/**
 * Helpers de presentación del directorio (spec 003 T7). Las ETIQUETAS son claves
 * i18n (raíz `users.*`) que resuelve `t()`; los VALUES crudos del contrato
 * (`TenantAdmin`, `invited`…) nunca se muestran sin traducir: un valor fuera de
 * contrato cae en la etiqueta genérica «desconocido» (no se fuga texto técnico).
 */

export const USER_ROLE_VALUES = USER_ROLES;
export const MEMBER_STATUS_VALUES = MEMBER_STATUSES;

export function roleLabelKey(role: string): string {
  return (USER_ROLE_VALUES as readonly string[]).includes(role)
    ? `users.role.${role}`
    : 'users.role.unknown';
}

export function statusLabelKey(status: string): string {
  return (MEMBER_STATUS_VALUES as readonly string[]).includes(status)
    ? `users.status.${status}`
    : 'users.status.unknown';
}

/** Fecha corta en el idioma activo; `null` si el valor no es fecha válida. */
export function formatContractDate(
  value: string | null | undefined,
  language: string,
): string | null {
  if (value === undefined || value === null || value === '') {
    return null;
  }
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) {
    return null;
  }
  return new Intl.DateTimeFormat(language, { dateStyle: 'medium' }).format(date);
}

/** ¿Fila gestionable (transiciones §6)? Desactivar solo desde `active`. */
export function canDeactivate(user: UserListItem): boolean {
  return user.status === 'active';
}

/** Activar cubre `Invited→Active` y `Deactivated→Active` (§6). */
export function canActivate(user: UserListItem): boolean {
  return user.status === 'invited' || user.status === 'deactivated';
}

/** El cambio de rol no aplica sobre una membership `deactivated` (InvalidTransition). */
export function canChangeRole(user: UserListItem): boolean {
  return user.status === 'invited' || user.status === 'active';
}
