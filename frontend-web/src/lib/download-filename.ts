/**
 * Núcleo compartido de saneado de nombres de fichero de descarga (WEB-003,
 * spec 017). Regla de seguridad, no de presentación: un nombre sugerido por el
 * server o por una cabecera es INPUT NO CONFIABLE (AGENTS §3) y nunca puede
 * escribir rutas ni hacer path traversal — se conserva solo el BASENAME y se
 * eliminan comillas, punto y coma y caracteres de control.
 *
 * Vive en `src/lib` (lib transversal, como `password-policy.ts`) y NO dentro de
 * un feature: duplicar esta regla fue precisamente lo que permitió la deriva
 * entre `features/privacy/lib/download.ts` (que sí forzaba basename) y
 * `features/incidents/lib/incident-attachments.ts` (que no, WEB-003). Compartir
 * `src/lib` no viola el límite de bounded contexts (no es import entre
 * features, AGENTS §2).
 */

/**
 * Reduce un nombre crudo a su basename saneado: divide por `/` Y `\` (ambos
 * separadores, porque el navegador no decide el SO del usuario), quita
 * `"`, `;` y la clase Unicode de control (`\p{Cc}` evita literales de control
 * en la regex, regla `no-control-regex`) y recorta espacios. `null` si no
 * queda nombre: la capa llamadora aplica SU fallback (cada feature decide el
 * nombre por defecto, nunca este helper).
 */
export function sanitizeDownloadFilename(raw: string): string | null {
  const basename = raw.split(/[\\/]/u).pop() ?? '';
  const cleaned = basename.replace(/[";\p{Cc}]/gu, '').trim();
  return cleaned === '' ? null : cleaned;
}
