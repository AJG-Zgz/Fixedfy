/**
 * Reglas de presentación de los adjuntos (spec 008 §6, tarea T5 web). Son
 * réplica de PRESENTACIÓN, nunca autoridad: los tipos que se previsualizan son
 * las imágenes seguras de D5 (el inline del server es la referencia) y el
 * backend revalida todo en la subida (allowlist D3 + magic bytes, 413/415/422).
 * Módulo propio del feature (features = bounded contexts, AGENTS §2 — espejo
 * deliberado del `lib/download.ts` de privacy, no import entre features).
 */

/**
 * Content-types CANÓNICOS previsualizables como `<img>` (D5: inline solo
 * png/jpeg/gif/webp). Comparación exacta tras normalizar; cualquier otro valor
 * (p. ej. `text/html` mintiendo ser imagen) NO se previsualiza: fail-closed de
 * render. La descarga de no-imágenes usa `<a download>` sin interpretar el blob.
 */
const SAFE_IMAGE_CONTENT_TYPES: ReadonlySet<string> = new Set([
  'image/png',
  'image/jpeg',
  'image/gif',
  'image/webp',
]);

/** ¿El content-type del contrato es una imagen segura previsualizable? */
export function isSafeImageContentType(contentType: string | undefined): boolean {
  const normalized = (contentType ?? '').trim().toLowerCase();
  return SAFE_IMAGE_CONTENT_TYPES.has(normalized);
}

/**
 * Tamaño legible (KB/MB, base 1024 — el mismo techo de 10 MB de D3 queda
 * expresable) con separador decimal localizado. `null` si el valor no es un
 * número finito ≥ 0 (contrato defensivo: nunca se pinta crudo técnico; la UI
 * aplica su clave de fallback).
 */
export function formatAttachmentSize(
  bytes: number | undefined,
  language: string,
): string | null {
  if (bytes === undefined || !Number.isFinite(bytes) || bytes < 0) {
    return null;
  }
  const kib = bytes / 1024;
  const mib = kib / 1024;
  const numberFormatter = new Intl.NumberFormat(language, { maximumFractionDigits: 1 });
  if (bytes < 1024) {
    return `${String(bytes)} B`;
  }
  if (mib < 1) {
    return `${numberFormatter.format(kib)} KB`;
  }
  return `${numberFormatter.format(mib)} MB`;
}

/** Nombre de descarga si el ítem del contrato viniera sin `file-name`. */
export const ATTACHMENT_DOWNLOAD_FALLBACK_FILENAME = 'adjunto';

/**
 * Retraso hasta liberar la object-URL tras el click: un revoke síncrono puede
 * cancelar la descarga en algunos navegadores (patrón de `privacy/lib/download`,
 * reimplementado aquí por contexto acotado; 1 s basta para que el navegador
 * abrace el blob).
 */
const REVOKE_DELAY_MS = 1000;

/**
 * Guarda un blob como fichero vía `<a download>` temporal. El nombre llega del
 * backend YA SANEADO (D8: sin separadores ni control chars); aun así se quitan
 * posibles caracteres de control por defensa en profundidad (el input es
 * no-confiable, AGENTS §3). El ancla es un mecanismo funcional, no UI (sin
 * estilos, como en privacy).
 */
export function saveAttachmentBlob(blob: Blob, rawFilename: string): void {
  // `\p{Cc}` = clase de control Unicode (evita literales de control en el
  // regex, regla `no-control-regex`); además se recorta y se impide vacío.
  const filename = rawFilename.replace(/[";\p{Cc}]/gu, '').trim() || ATTACHMENT_DOWNLOAD_FALLBACK_FILENAME;
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = filename;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  window.setTimeout(() => {
    URL.revokeObjectURL(url);
  }, REVOKE_DELAY_MS);
}
