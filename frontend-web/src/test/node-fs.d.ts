/**
 * Declaración ambient mínima para los tests de diseño (T7a).
 *
 * El proyecto NO incluye `@types/node` (AGENTS §9: mínima huella de
 * dependencias; ver el comentario equivalente en `vite.config.ts`). El test
 * del design system solo necesita leer `src/styles.css` desde disco, así que
 * se declara explícitamente esa única función (nunca se ejecuta en el bundle).
 */
declare module 'node:fs' {
  export function readFileSync(path: string | URL, encoding: 'utf8'): string;
}

// `import.meta.dirname` es un polyfill que Vitest inyecta en los módulos de
// test (ruta absoluta en disco del fichero); `vite/client` no lo declara.
interface ImportMeta {
  readonly dirname: string;
}
