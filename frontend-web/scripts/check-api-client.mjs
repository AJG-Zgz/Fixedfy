#!/usr/bin/env node
/**
 * T7.2 — Check de sincronía/determinismo del api-client.
 *
 * Regenera el schema en memoria desde el fixture (o --spec / FIXEDFY_SWAGGER_URL
 * en CI 9.x con el swagger real) y compara el hash sha256 con el fichero
 * commitado src/api-client/schema.ts. Sale con error si hay drift: el pipeline
 * es determinista (doble generación = mismo hash), así que cualquier diff es
 * una diferencia real de contrato.
 */
import { existsSync, readFileSync } from 'node:fs';
import process from 'node:process';
import {
  SAMPLE_SPEC_PATH,
  SCHEMA_OUTPUT_PATH,
  parseArgs,
  renderSchema,
  sha256,
} from './api-client-lib.mjs';

async function main() {
  const args = parseArgs(process.argv.slice(2), SAMPLE_SPEC_PATH);
  if (args.help) {
    process.stdout.write(
      `Uso: node scripts/check-api-client.mjs [--spec <url|ruta>]\n` +
        `  Comparar el schema regenerado con ${SCHEMA_OUTPUT_PATH}\n`,
    );
    return;
  }

  if (!existsSync(SCHEMA_OUTPUT_PATH)) {
    process.stderr.write(
      `[check:api-client] FALLO: falta ${SCHEMA_OUTPUT_PATH}. Ejecuta npm run generate:api-client:sample\n`,
    );
    process.exitCode = 1;
    return;
  }

  const generated = await renderSchema(args.spec);
  const generatedHash = sha256(generated);
  const committedHash = sha256(readFileSync(SCHEMA_OUTPUT_PATH, 'utf8'));

  process.stdout.write(
    `[check:api-client] spec=${args.spec}\n` +
      `[check:api-client] hash_regenerado=${generatedHash}\n` +
      `[check:api-client] hash_en_repo=${committedHash}\n`,
  );

  if (generatedHash !== committedHash) {
    process.stderr.write(
      '[check:api-client] DRIFT: api-client desincronizado del contrato. ' +
        'Regenera (npm run generate:api-client[:sample]) y commitea el resultado.\n',
    );
    process.exitCode = 1;
  } else {
    process.stdout.write('[check:api-client] OK: api-client sincronizado (pipeline determinista).\n');
  }
}

main().catch((error) => {
  process.stderr.write(
    `[check:api-client] FALLO: ${error instanceof Error ? error.message : String(error)}\n`,
  );
  process.exitCode = 1;
});
