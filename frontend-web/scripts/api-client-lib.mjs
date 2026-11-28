/**
 * Utilidades compartidas por generate-api-client.mjs y check-api-client.mjs
 * (T7.2). openapi-typescript no emite marcas de tiempo, así que la salida es
 * determinista: misma spec => mismo hash. Eso es lo que explota
 * `check:api-client` y el futuro job de CI (9.x).
 */
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import process from 'node:process';
import { fileURLToPath } from 'node:url';
import openapiTS, { astToString } from 'openapi-typescript';

const HERE = dirname(fileURLToPath(import.meta.url));
export const PROJECT_ROOT = resolve(HERE, '..');

/** Swagger del backend en dev (README §7); solo válido si la API está arriba. */
export const DEFAULT_SPEC_URL = 'http://localhost:7001/swagger/v1/swagger.json';

/** Fixture mini OpenAPI 3 con la superficie de specs/001 (determinismo sin backend). */
export const SAMPLE_SPEC_PATH = resolve(PROJECT_ROOT, 'fixtures/swagger.sample.json');

/** Salida generada; NO editar a mano. */
export const SCHEMA_OUTPUT_PATH = resolve(PROJECT_ROOT, 'src/api-client/schema.ts');

/**
 * parsea `--spec <url|ruta>` y `--out <ruta>`. `defaultSpec` permite que
 * generate apunte al swagger real y check al fixture por defecto.
 */
export function parseArgs(argv, defaultSpec) {
  const args = {
    spec: process.env.FIXEDFY_SWAGGER_URL ?? defaultSpec,
    out: SCHEMA_OUTPUT_PATH,
  };
  for (let index = 0; index < argv.length; index += 1) {
    const token = argv[index];
    if (token === '--spec') {
      index += 1;
      const value = argv[index];
      if (typeof value !== 'string') throw new Error('--spec necesita un valor (URL o ruta)');
      args.spec = value;
    } else if (token === '--out') {
      index += 1;
      const value = argv[index];
      if (typeof value !== 'string') throw new Error('--out necesita una ruta');
      args.out = resolve(process.cwd(), value);
    } else if (token === '--help' || token === '-h') {
      args.help = true;
    } else {
      throw new Error(`Argumento no reconocido: ${token ?? ''}`);
    }
  }
  return args;
}

/** Genera el texto de schema.ts desde una URL remota o un fichero local. */
export async function renderSchema(spec) {
  const source = /^https?:\/\//i.test(spec)
    ? new URL(spec)
    : JSON.parse(readFileSync(resolve(PROJECT_ROOT, spec), 'utf8'));
  const ast = await openapiTS(source);
  return astToString(ast);
}

export function sha256(text) {
  return createHash('sha256').update(text, 'utf8').digest('hex');
}
