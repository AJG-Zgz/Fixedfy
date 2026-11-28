#!/usr/bin/env node
/**
 * check:api-client — puerta de determinismo/sincronía del contrato (design.md
 * decisión 8 + riesgo "drift api-client"). Regenera el esquema desde el fixture
 * dos veces a memoria/temp y compara SHA-256 entre ambas y contra el fichero
 * versionado src/api-client/schema.ts. Falla (exit 1) ante cualquier diff,
 * igual que hará CI: "regenera y compara hash".
 */
import { createHash } from 'node:crypto';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';

const repoRoot = join(import.meta.dirname, '..');
const input = join(repoRoot, 'fixtures', 'swagger.sample.json');
const committed = join(repoRoot, 'src', 'api-client', 'schema.ts');

const sha256 = (bytesOrText) =>
  createHash('sha256').update(bytesOrText).digest('hex');

function generate(destPath) {
  execFileSync(
    process.execPath,
    [
      join(repoRoot, 'node_modules', 'openapi-typescript', 'bin', 'cli.js'),
      input,
      '-o',
      destPath,
    ],
    { cwd: repoRoot, stdio: 'pipe' },
  );
}

const workDir = mkdtempSync(join(tmpdir(), 'fixedfy-apiclient-'));
try {
  const a = join(workDir, 'schema.a.ts');
  const b = join(workDir, 'schema.b.ts');
  generate(a);
  generate(b);

  const hashA = sha256(readFileSync(a));
  const hashB = sha256(readFileSync(b));
  const hashCommitted = sha256(readFileSync(committed));

  console.log(`doble-generación A: ${hashA}`);
  console.log(`doble-generación B: ${hashB}`);
  console.log(`versionado       : ${hashCommitted}`);

  if (hashA !== hashB) {
    console.error('FAIL: la generación no es determinista (A != B).');
    process.exit(1);
  }
  if (hashA !== hashCommitted) {
    console.error(
      'FAIL: src/api-client/schema.ts está obsoleto respecto al fixture. Ejecuta `npm run generate:api-client` y sube el diff.',
    );
    process.exit(1);
  }
  console.log('OK: contrato determinista y sincronizado con el fixture.');
} finally {
  rmSync(workDir, { recursive: true, force: true });
}
