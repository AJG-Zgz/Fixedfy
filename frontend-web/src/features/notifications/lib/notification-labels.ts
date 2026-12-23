/**
 * Etiquetas i18n del tipo de notificación (spec 009 T4). El cable trae el enum
 * de dominio como string kebab (decisión T3): `incident-created`,
 * `incident-assigned`, `incident-state-resolved`, `incident-state-rejected`,
 * `incident-commented`, `incident-attachment-added`. La UI NUNCA intercala el
 * string crudo en el DOM sin traducir: los tipos no reconocidos (contrato
 * defensivo: campos opcionales) caen a `notifications.types.unknown` — mismo
 * criterio que `incident.status.unknown` (006/007).
 */

/** Catálogo del contrato (schema.ts: union de `type`). */
export const NOTIFICATION_TYPES = [
  'incident-created',
  'incident-assigned',
  'incident-state-resolved',
  'incident-state-rejected',
  'incident-commented',
  'incident-attachment-added',
] as const;

export type NotificationType = (typeof NOTIFICATION_TYPES)[number];

const KNOWN_TYPES: ReadonlySet<string> = new Set<string>(NOTIFICATION_TYPES);

/** Clave i18n (raíz `notifications.types.*`) para cualquier `type` del cable. */
export function notificationTypeKey(type: string | undefined): string {
  return type !== undefined && KNOWN_TYPES.has(type)
    ? `notifications.types.${type}`
    : 'notifications.types.unknown';
}
