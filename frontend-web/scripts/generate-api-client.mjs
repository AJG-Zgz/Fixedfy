#!/usr/bin/env node
/**
 * T7.2 — Genera src/api-client/schema.ts desde OpenAPI con openapi-typescript.
 *
 * Modos:
 *   node scripts/generate-api-client.mjs
 *       -> usa el swagger del backend (default http://localhost:7001/swagger/v1/swagger.json,
 *          o la env FIXEDFY_SWAGGER_URL). Requiere la API en marcha.
 *   node scripts/generate-api-client.mjs --spec fixtures/swagger.sample.json
 *       -> modo fixture determinista (backend en construcción; CI 9.x usará
 *          el swagger real con este mismo pipeline).
 *   --out <ruta> escribe en otra ubicación (verificación de doble generación).
 */
import { mkdirSync, writeFileSync } from 'node:fs';
import process from 'node:process';
import { dirname } from 'node:path';
import {
  DEFAULT_SPEC_URL,
  SCHEMA_OUTPUT_PATH,
  parseArgs,
  renderSchema,
  sha256,
} from './api-client-lib.mjs';

const HELP = `Uso: node scripts/generate-api-client.mjs [--spec <url|ruta>] [--out <ruta>]
  --spec  URL o fichero OpenAPI (default: ${DEFAULT_SPEC_URL}; fixture: fixtures/swagger.sample.json)
  --out   fichero de salida (default: ${SCHEMA_OUTPUT_PATH})
`;

async function main() {
  const args = parseArgs(process.argv.slice(2), DEFAULT_SPEC_URL);
  if (args.help) {
    process.stdout.write(HELP);
    return;
  }
  const contents = await renderSchema(args.spec);
  mkdirSync(dirname(args.out), { recursive: true });
  writeFileSync(args.out, contents, 'utf8');
  process.stdout.write(
    `[generate:api-client] spec=${args.spec}\n` +
      `[generate:api-client] out=${args.out}\n` +
      `[generate:api-client] sha256=${sha256(contents)}\n`,
  );
}

main().catch((error) => {
  process.stderr.write(
    `[generate:api-client] FALLO: ${error instanceof Error ? error.message : String(error)}\n`,
  );
  process.exitCode = 1;
});
