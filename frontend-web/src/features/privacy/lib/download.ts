/**
 * Guardado en disco del blob de exportación RGPD y parseo del nombre de fichero
 * que sugiere el server (spec 004 US-7 / BE-04: `Content-Disposition:
 * attachment; filename=fixedfy-data-YYYYMMDD.json`). El contenido del JSON
 * exportado NUNCA se interpreta ni se loguea aquí: son datos personales que
 * solo viajan al disco del usuario vía descarga (H-14).
 */

/** Fallback si la cabecera falta o viene corrupta (mismo patrón de nombre). */
export const EXPORT_FALLBACK_FILENAME = 'fixedfy-data.json';

// `filename*` (RFC 5987/6266: `UTF-8''percent-encoded`) tiene prioridad sobre
// `filename`; regex sin flag g para que `exec` devuelva grupos estables.
const FILENAME_STAR = /filename\*\s*=\s*([^;]+)/iu;
const FILENAME = /(?:^|[;\s])filename\s*=\s*(?:"([^"]*)"|([^;]+))/iu;

/**
 * Sanea un nombre proveniente de una cabecera no confiable: quita el prefijo
 * charset RFC 5987, decide porcentual-code, conserva solo el BASENAME (una
 * cabecera maliciosa no puede escribir rutas ni hacer path traversal) y elimina
 * comillas, punto y coma y caracteres de control. `null` si no queda nombre.
 */
function sanitizeFilename(raw: string): string | null {
  let value = raw.trim();
  const rfc5987 = /^[\w-]+'[^']*'(.*)$/su.exec(value);
  if (rfc5987?.[1] !== undefined) {
    value = rfc5987[1];
    try {
      value = decodeURIComponent(value);
    } catch {
      // Porcentaje mal formado: se conserva el texto crudo (sigue saneándose).
    }
  }
  const basename = value.split(/[\\/]/u).pop() ?? '';
  // `\p{Cc}` = toda la clase de control Unicode (evita el literal de control en
  // la regex: mismo efecto, compatible con la regla `no-control-regex`).
  const cleaned = basename.replace(/[";\p{Cc}]/gu, '').trim();
  return cleaned === '' ? null : cleaned;
}

/**
 * Extrae el nombre de fichero de una cabecera `Content-Disposition` (tolera
 * `filename="…"`, `filename=…` sin comillas y `filename*=UTF-8''…`). `null` si
 * la cabecera falta o no aporta nombre (la capa API aplica el fallback).
 */
export function filenameFromContentDisposition(header: string | null): string | null {
  if (header === null) {
    return null;
  }
  const star = FILENAME_STAR.exec(header);
  const starred = star?.[1] === undefined ? null : sanitizeFilename(star[1]);
  if (starred !== null) {
    return starred;
  }
  const plain = FILENAME.exec(header);
  const candidate = plain?.[1] ?? plain?.[2];
  return candidate === undefined ? null : sanitizeFilename(candidate);
}

/**
 * Retraso hasta liberar la object-URL tras el click: un revoke síncrono puede
 * cancelar la descarga en algunos navegadores (patrón usado por librerías de
 * descarga); 1 s es suficiente para que el navegador abrace el blob.
 */
const REVOKE_DELAY_MS = 1000;

/**
 * Descarga un blob como fichero con el nombre dado. El `<a download>` temporal
 * es un mecanismo funcional (no UI), por eso no lleva estilos: todo el aspecto
 * lo aportan las clases del design system en los componentes (AGENTS §5).
 */
export function downloadBlob(blob: Blob, filename: string): void {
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
