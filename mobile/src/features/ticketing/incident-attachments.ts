import type { components } from '@/api-client/schema';

import { canCommentStatus } from './incident-lifecycle';

/**
 * Lógica pura de adjuntos (spec 008 §7, tarea T6 móvil). Espejo del diseño de
 * la web §6 y de las decisiones D2/D3/D5 del backend (T1–T4): sin React, sin
 * red, sin i18next — solo funciones deterministas testeables. La autoridad es
 * SIEMPRE el backend (allowlist + magic bytes D3 fail-closed, límite 10 MB,
 * cuota D6): este módulo gobierna SOLO el render y la UX (pre-guards locales
 * que evitan tráfico inútil, nunca seguridad).
 *
 * Enmienda 1 (008): el cliente solo conoce `attachmentId`; `storageKey` JAMÁS
 * aparece en el contrato (la descarga va por
 * `GET /api/v1/incidents/{id}/attachments/{attachmentId}`).
 */

/** Item de adjunto del detalle (008 US-3; SIN clave de storage, DESC). */
export type IncidentAttachment = components['schemas']['AttachmentItemResponse'];

/**
 * Allowlist D3 (spec 008 §1): los 10 MIME declarados. El backend confirma con
 * magic bytes (fail-closed): una coincidencia aquí NUNCA garantiza aceptación,
 * solo evita subidas que van a 415 seguro.
 */
export const ATTACHMENT_MIME_ALLOWLIST = [
  'application/pdf',
  'image/png',
  'image/jpeg',
  'image/gif',
  'image/webp',
  'text/plain',
  'text/csv',
  'application/zip',
  'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
] as const;

const ALLOWLIST_SET: ReadonlySet<string> = new Set<string>(ATTACHMENT_MIME_ALLOWLIST);

/** Límite D3: 10 MB por fichero (pre-guard local de UX; la autoridad es 413). */
export const ATTACHMENT_MAX_BYTES = 10 * 1024 * 1024;

/**
 * Imágenes inline-seguras (D5): los únicos tipos con vista previa dentro de la
 * app. El resto se descarga a caché (previsualización de Office/PDF fuera del
 * alcance MVP, spec 008 §1).
 */
export const IMAGE_PREVIEW_MIME_TYPES = [
  'image/png',
  'image/jpeg',
  'image/gif',
  'image/webp',
] as const;

const IMAGE_PREVIEW_SET: ReadonlySet<string> = new Set<string>(IMAGE_PREVIEW_MIME_TYPES);

/** Extensión (minúscula, sin punto) → MIME canónico de la allowlist D3. */
const EXTENSION_MIME: Readonly<Record<string, string>> = {
  pdf: 'application/pdf',
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  gif: 'image/gif',
  webp: 'image/webp',
  txt: 'text/plain',
  csv: 'text/csv',
  zip: 'application/zip',
  docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
};

/** Nombre saneado por el backend (D8) como string plano; '' si falta o basura. */
export function attachmentDisplayName(attachment: IncidentAttachment): string {
  const raw = attachment['file-name'];
  return typeof raw === 'string' ? raw.trim() : '';
}

/** Id de cable del adjunto; '' si el contrato no lo trae (fila sin acciones). */
export function attachmentIdOf(attachment: IncidentAttachment): string {
  const raw = attachment.id;
  return typeof raw === 'string' ? raw.trim() : '';
}

/** True si el tipo CANÓNICO del contrato permite preview inline (D5). */
export function isPreviewableImage(attachment: IncidentAttachment): boolean {
  const raw = attachment['content-type'];
  const value = typeof raw === 'string' ? raw.trim().toLowerCase() : '';
  return IMAGE_PREVIEW_SET.has(value);
}

/**
 * ¿Se ofrece el botón de subida? Spec 008 D2 espeja D8 de 007: `Closed`
 * congela el historial → 409 seguro; en el resto de estados la subida depende
 * del permiso `Incident:Comment` (D1), que TODOS los roles del catálogo 003
 * tienen — la autoridad es el backend (403). Solo GOBIERNA EL RENDER.
 */
export function canUploadAttachments(status: string | null | undefined): boolean {
  return canCommentStatus(status);
}

/**
 * Tamaño legible determinista (sin `toLocaleString`: Hermes/Node no divergen):
 * `512 B`, `2 KB`, `1.5 MB`. `null` para ausente/no finito/negativo (la pila
 * degrada a un marcador, nunca a un tamaño inventado).
 */
export function attachmentSizeLabel(sizeBytes: number | null | undefined): string | null {
  if (typeof sizeBytes !== 'number' || !Number.isFinite(sizeBytes) || sizeBytes < 0) {
    return null;
  }
  if (sizeBytes < 1024) {
    return `${String(sizeBytes)} B`;
  }
  const kilobytes = sizeBytes / 1024;
  if (kilobytes < 1024) {
    return `${trimUnit(kilobytes)} KB`;
  }
  return `${trimUnit(kilobytes / 1024)} MB`;
}

function trimUnit(value: number): string {
  const rounded = Math.round(value * 10) / 10;
  return Number.isInteger(rounded) ? String(rounded) : rounded.toFixed(1);
}

/**
 * MIME declarado para la subida (el backend lo REvalida con magic bytes, D3
 * fail-closed): extensión de la allowlist primero (determinista), y solo como
 * residuo el tipo detectado por el SO si es miembro de la allowlist. `null`
 * (tipo no listable) ⇒ el flujo local aborta con `Attachment.InvalidType` sin
 * generar tráfico.
 */
export function guessAttachmentContentType(
  fileName: string,
  detectedType: string | null | undefined,
): string | null {
  const dot = fileName.lastIndexOf('.');
  const extension = dot > 0 ? fileName.slice(dot + 1).trim().toLowerCase() : '';
  const byExtension = extension === '' ? undefined : EXTENSION_MIME[extension];
  if (byExtension !== undefined) {
    return byExtension;
  }
  const declared = typeof detectedType === 'string' ? detectedType.trim().toLowerCase() : '';
  return declared !== '' && ALLOWLIST_SET.has(declared) ? declared : null;
}

/**
 * Separador del namespace local de adjuntos (`${id}--${base}`): dos tokens
 * saneados (ninguno puede contener `--`, ver `sanitizeToken`) unidos por este
 * literal. Es lo que convierte el nombre en un **namespace reconocible** —
 * `isAttachmentCacheFileName` es su inverso (MOB-001, spec 017).
 */
const CACHE_NAME_SEPARATOR = '--';

/** Token ya saneado (charset de `sanitizeToken`): sin separadores ni control. */
const CACHE_NAME_TOKEN = /^[A-Za-z0-9._-]+$/u;

/**
 * Nombre saneado para la caché local de la app. Defensa en profundidad
 * (D8 ya sanea en el servidor): solo `[A-Za-z0-9._-]`; cualquier otro carácter
 * (separadores de ruta, control, unicode) se convierte en `-`. Traversal
 * imposible POR CONSTRUCCIÓN: sin `/` ni `\` puede salir del directorio base.
 */
export function safeCacheFileName(attachmentId: string, fileName: string): string {
  const id = sanitizeToken(attachmentId, 36) || 'attachment';
  const base = sanitizeToken(fileName, 80) || 'file';
  return `${id}${CACHE_NAME_SEPARATOR}${base}`;
}

/**
 * MOB-001 (spec 017): inverso de `safeCacheFileName` — reconoce si un nombre
 * que hay en `Paths.cache` pertenece al namespace de adjuntos de la app, para
 * poder barrerlo al cerrar sesión sin tocar ficheros de otros módulos.
 *
 * Criterio ESTRICTO (no un `includes('--')` cualquiera): el nombre ha de ser
 * exactamente DOS tokens de `sanitizeToken` unidos por el separador, de modo
 * que cada parte
 * - use solo `[A-Za-z0-9._-]`,
 * - no empiece ni termine en `-`/`.` (los recorta `sanitizeToken`),
 * - no contenga `--` en su interior (los colapsa `sanitizeToken`).
 *
 * LIMITACIÓN documentada: no puede discriminar un nombre ajeno que casualmente
 * cumpla la forma. Por eso el barrido (a) solo mira `Paths.cache` — el
 * directorio que el SO puede vaciar en cualquier momento, no es registro
 * permanente — y (b) se complementa con el registro exacto de escrituras en
 * `attachment-transfer.ts`, que es la vía primaria.
 */
export function isAttachmentCacheFileName(name: string): boolean {
  const parts = name.split(CACHE_NAME_SEPARATOR);
  if (parts.length !== 2) {
    return false;
  }
  return parts.every((part) => isCacheNameToken(part));
}

function isCacheNameToken(value: string): boolean {
  return (
    value !== '' &&
    CACHE_NAME_TOKEN.test(value) &&
    !value.startsWith('-') &&
    !value.startsWith('.') &&
    !value.endsWith('-') &&
    !value.endsWith('.')
  );
}

function sanitizeToken(value: string, maxLength: number): string {
  const cleaned = value
    .replace(/[^A-Za-z0-9._-]+/gu, '-')
    .replace(/-{2,}/gu, '-')
    .replace(/^[-.]+|[-.]+$/gu, '');
  return cleaned.slice(0, maxLength);
}
