import { File, Paths } from 'expo-file-system';

import {
  ATTACHMENT_MAX_BYTES,
  ATTACHMENT_MIME_ALLOWLIST,
  guessAttachmentContentType,
  safeCacheFileName,
  type IncidentAttachment,
} from './incident-attachments';
import { TicketingApiError } from './ticketing-errors';
import {
  ticketingApi,
  type UploadAttachmentInput,
} from './ticketing-api';

/**
 * Transferencia de adjuntos en dispositivo (spec 008 §7, tarea T6 móvil).
 * Único punto de la app que toca `expo-file-system`: la subida y la descarga
 * de CONTENIDO viajan SIEMPRE por el api-client autenticado (AGENTS.md §5 —
 * ningún transporte alterno, ninguna URL pública, `storageKey` inalcanzable
 * por contrato, Enmienda 1).
 *
 * ## Picker sin dependencias nuevas (decisión plan 008 §6)
 * El proyecto NO declara `expo-document-picker`/`expo-image-picker` (prohibido
 * añadir deps no declaradas, AGENTS.md §9). El SDK 58 ya trae
 * `expo-file-system` (módulo core incluido por `expo@58.1.0`, MIT): su
 * `File.pickFileAsync` abre el selector de documentos del sistema
 * (SAF `ACTION_OPEN_DOCUMENT` en Android, `UIDocumentPickerViewController`
 * en iOS) con filtro MIME — alternativa mínima del SDK existente, documentada
 * aquí. No requiere permisos declarados ni plugin extra en app.json: el
 * usuario entrega el fichero voluntariamente a través del sistema.
 *
 * ## Seguridad (MASVS-STORAGE / MASVS-PLATFORM)
 * - Pre-guards locales SOLO de UX (tipo no listable, >10 MB, vacío): fallan
 *   CERRADOS y reutilizan los códigos estables del contrato (`Attachment.*`
 *   con `status: 0` = no llegó al servidor). La autoridad real es el backend
 *   (magic bytes D3, 413/415/422/403/409).
 * - Contenido descrito en la CACHÉ PRIVADA de la app (`Paths.cache`,
 *   ficheros cifrados en reposo según la política de la plataforma para el
 *   almacenamiento interno de la app; el SO puede purgarla — es cache, no
 *   registro). Nombres locales generados con `safeCacheFileName` (sin
 *   separadores: traversal imposible por construcción).
 * - El sharing externo (`expo-sharing`, no instalado) y el visor de sistema
 *   (`File.preview`, dependiente de apps del dispositivo) quedan FUERA: la
 *   previsualización Office/PDF está declarada fuera de alcance MVP (spec
 *   008 §1). Limitación reportada para T7 + `PENDING_DYNAMIC_TEST`.
 */

export interface AttachmentDownloadApi {
  readonly downloadIncidentAttachment: (
    id: string,
    attachmentId: string,
  ) => Promise<Uint8Array>;
}

/** Fichero ya escrito en la caché privada de la app. */
export interface SavedAttachment {
  /** `file://…` dentro de `Paths.cache` (fuente segura para `<Image>`). */
  readonly uri: string;
  readonly fileName: string;
  readonly byteLength: number;
}

export interface AttachmentTransfer {
  /**
   * Abre el picker del sistema y resuelve la entrada de subida (variante
   * `sourceUri`, stream desde disco). `null` si el usuario cancela. Lanza
   * `TicketingApiError` local (`Attachment.*`, status 0) si el fichero no
   * puede entrar en el contrato D3/D8.
   */
  pickAttachment(): Promise<UploadAttachmentInput | null>;
  /**
   * Descarga autenticada por `attachmentId` (008 US-2) y guarda el contenido
   * en la caché privada. Devuelve el `file://` resultante (preview de
   * imágenes y guardado del resto comparten este camino).
   */
  saveToCache(incidentId: string, attachment: IncidentAttachment): Promise<SavedAttachment>;
}

/** Filtro MIME del picker = allowlist D3 exacta (copias mutables del array). */
const PICKER_MIME_TYPES: readonly string[] = [...ATTACHMENT_MIME_ALLOWLIST];

function readText(value: unknown): string {
  return typeof value === 'string' ? value.trim() : '';
}

export function createAttachmentTransfer(api: AttachmentDownloadApi = ticketingApi): AttachmentTransfer {
  return {
    async pickAttachment(): Promise<UploadAttachmentInput | null> {
      // Copia mutable: `PickFileGeneralOptions.mimeTypes` es `string | string[]`
      // (un `readonly string[]` no casa con las sobrecargas de `pickFileAsync`).
      const picked = await File.pickFileAsync({ mimeTypes: [...PICKER_MIME_TYPES] });
      if (picked.canceled === true) {
        return null;
      }
      const file = picked.result;
      const fileName = readText(file.name) !== '' ? readText(file.name) : 'adjunto';
      // MIME declarado: extensión de la allowlist primero; el SO solo como
      // residuo y solo si es miembro. Nada fuera de D3 sale hacia la red.
      const contentType = guessAttachmentContentType(fileName, file.type);
      if (contentType === null) {
        throw new TicketingApiError({ code: 'Attachment.InvalidType', status: 0 });
      }
      const size = typeof file.size === 'number' && Number.isFinite(file.size) ? file.size : -1;
      if (size === 0) {
        throw new TicketingApiError({ code: 'Attachment.InvalidSize', status: 0 });
      }
      if (size > ATTACHMENT_MAX_BYTES) {
        throw new TicketingApiError({ code: 'Attachment.TooLarge', status: 0 });
      }
      const sourceUri = readText(file.uri);
      if (sourceUri === '') {
        // Picker devolvió una referencia sin URI legible (degenerado): no hay
        // qué subir. Fallback genérico, nunca texto técnico al usuario.
        throw new TicketingApiError({ code: 'ValidationFailed', status: 0 });
      }
      return { fileName, contentType, sourceUri };
    },

    async saveToCache(incidentId: string, attachment: IncidentAttachment): Promise<SavedAttachment> {
      const attachmentId = readText(attachment.id);
      if (incidentId.trim() === '' || attachmentId === '') {
        // Fila sin id (contrato degenerado): degrada al 404 uniforme del
        // contrato sin tocar la red (no revela existencia ni provoca reintentos).
        throw new TicketingApiError({ code: 'IncidentNotFound', status: 404 });
      }
      const bytes = await api.downloadIncidentAttachment(incidentId, attachmentId);
      const fileName = safeCacheFileName(attachmentId, readText(attachment['file-name']));
      const target = new File(Paths.cache, fileName);
      await target.write(bytes);
      return { uri: target.uri, fileName, byteLength: bytes.byteLength };
    },
  };
}

/** Transferencia única de la app (la pantalla la consume; inyectable en tests). */
export const attachmentTransfer: AttachmentTransfer = createAttachmentTransfer();
