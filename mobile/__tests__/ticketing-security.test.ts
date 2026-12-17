/**
 * Spec 006 T6 — guard estático anti-XSS/PII del feature (variante de escaneo de
 * fuente del patrón anti-regresión de `session-store-lint.test.ts` de 004): la
 * descripción Markdown se pinta como TEXTO PLANO (D2); cualquier refactor que
 * introduzca WebView/HTML crudo, `fetch` suelto (AGENTS.md §5), almacenamiento
 * paralelo de sesión (MOB-S10), `console.*` (PII en logs) o `eval` debe romper
 * CI aquí. Se escanea el CÓDIGO (comentarios de bloque/línea stripados: la
 * documentación nombra conscientemente lo vetado para disuadir).
 */
import { existsSync, readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';

const MOBILE_ROOT = path.resolve(__dirname, '..');

const SCOPES: readonly string[] = [
  path.join(MOBILE_ROOT, 'src/features/ticketing'),
  ...[
    'src/screens/incidents-list-screen.tsx',
    'src/screens/incident-create-screen.tsx',
    'src/screens/incident-detail-screen.tsx',
    'app/tickets/new.tsx',
    'app/tickets/[id].tsx',
    'app/(tabs)/tickets.tsx',
  ].map((relative) => path.join(MOBILE_ROOT, relative)),
];

function sourceFiles(): string[] {
  const files: string[] = [];
  const visit = (target: string): void => {
    for (const entry of readdirSync(target, { withFileTypes: true })) {
      const full = path.join(target, entry.name);
      if (entry.isDirectory()) {
        visit(full);
      } else if (/\.tsx?$/u.test(entry.name)) {
        files.push(full);
      }
    }
  };
  for (const scope of SCOPES) {
    if (!existsSync(scope)) {
      continue;
    }
    try {
      visit(scope);
    } catch {
      files.push(scope);
    }
  }
  return [...new Set(files)];
}

/** Quita comentarios de bloque y de línea sin tocar el código vivo. */
function stripComments(source: string): string {
  return source.replace(/\/\*[\s\S]*?\*\//gu, ' ').replace(/^\s*\/\/.*$/gmu, ' ');
}

describe('T6 guard estático: superficies vetadas en el feature ticketing', () => {
  const files = sourceFiles();
  const codeOf = files.map((file) => ({
    file: path.relative(MOBILE_ROOT, file),
    code: stripComments(readFileSync(file, 'utf8')),
  }));

  it('hay ficheros que escanear (el gate no se silena solo)', () => {
    expect(files.length).toBeGreaterThanOrEqual(12);
  });

  const BANNED: readonly { pattern: RegExp; why: string }[] = [
    { pattern: /react-native-webview|<WebView\b|from ['"]react-native['"].*WebView/u, why: 'WebView ejecuta HTML (XSS, D2)' },
    { pattern: /dangerouslySetInnerHTML/u, why: 'inyección HTML cruda (XSS)' },
    { pattern: /\.innerHTML\s*=/u, why: 'parseo HTML (XSS en react-native-web)' },
    { pattern: /(^|[^.\w])fetch\s*\(/u, why: 'fetch suelto: el transporte es exclusivo del api-client (AGENTS.md §5)' },
    { pattern: /globalThis\.fetch|XMLHttpRequest/u, why: 'transporte sin api-client/interceptores' },
    { pattern: /expo-secure-store|AsyncStorage/u, why: 'MOB-S10: la sesión pertenece a session-store' },
    { pattern: /console\.(log|info|warn|error|debug)/u, why: 'sin PII/detalles en logs (AGENTS.md §3)' },
    { pattern: /\beval\s*\(|new Function\s*\(/u, why: 'ejecución dinámica de contenido' },
  ];

  it.each(BANNED)('ningún fichero del feature contiene: $why', ({ pattern }) => {
    const offenders = codeOf.filter(({ code }) => pattern.test(code)).map(({ file }) => file);
    expect(offenders).toEqual([]);
  });

  it('la pantalla de detalle usa SOLO <Text> para la descripción (testID único, sin hijos compuestos)', () => {
    const detail = codeOf.find(({ file }) => file.includes('incident-detail-screen'));
    expect(detail).toBeDefined();
    // El render de la descripción es `{data.description ?? ''}`: expresión de
    // string plano, sin mapeo a elementos (eso sería "trocear" el Markdown).
    expect(detail?.code).toMatch(/testID="incident-description">\s*\{data\.description \?\? ''\}/u);
  });
});
