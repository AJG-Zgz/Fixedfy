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

/**
 * Spec 008 (file-attachments) T6 — guard Enmienda 1: la clave de storage JAMÁS
 * llega al cliente. Doble barrera estática:
 * 1) El CONTRATO: ningún esquema `*Attachment*Response` del fixture swagger
 *    (fuente única de regeneración, T8) declara propiedades `/storage/i`. Si
 *    alguien añade `storageKey` al DTO, CI rompe aquí antes de que viaje al
 *    bundle. (Los escaneos de superficie vetada de arriba ya cubren los
 *    ficheros nuevos: `attachment-transfer.ts`/`incident-attachments.ts` viven
 *    bajo `src/features/ticketing`, y la pantalla está en SCOPES.)
 * 2) El GENERATED: `src/api-client/schema.ts` no menciona `storageKey` ni
 *    `storage-key`/`storage_key` en ningún identificador o literal (sí puede
 *    contener la palabra suelta `storage`: es la sonda de `HealthChecks`, sin
 *    relación con adjuntos). La descarga va SOLO por
 *    `GET /incidents/{id}/attachments/{attachmentId}`.
 */
interface SwaggerSchemaLike {
  readonly properties?: Record<string, unknown>;
}

interface SwaggerDocLike {
  readonly components?: { readonly schemas?: Record<string, SwaggerSchemaLike> };
}

describe('T6 guard 008 (Enmienda 1): storageKey inalcanzable por contrato', () => {
  const swaggerPath = path.join(MOBILE_ROOT, 'fixtures', 'swagger.sample.json');
  const doc = JSON.parse(readFileSync(swaggerPath, 'utf8')) as SwaggerDocLike;
  const schemas = Object.entries(doc.components?.schemas ?? {});
  const attachmentSchemas = schemas.filter(([name]) => /Attachment.*Response/u.test(name));

  it('el fixture declara los esquemas de adjunto esperados (el guard no se silena solo)', () => {
    const names = attachmentSchemas.map(([name]) => name).sort();
    expect(names).toEqual(['AttachmentItemResponse', 'UploadAttachmentResponse']);
  });

  it.each(attachmentSchemas)('0 propiedades /storage/i en %s (el id cableado no revela storage)', (name, schema) => {
    const offenders = Object.keys(schema.properties ?? {}).filter((prop) =>
      /storage/iu.test(prop),
    );
    expect(offenders).toEqual([]);
  });

  it('el api-client generado no contiene storageKey ni storage-key/storage_key', () => {
    const generated = readFileSync(path.join(MOBILE_ROOT, 'src', 'api-client', 'schema.ts'), 'utf8');
    expect(generated).not.toMatch(/storagekey/iu);
    expect(generated).not.toMatch(/storage[-_]key/iu);
  });
});
