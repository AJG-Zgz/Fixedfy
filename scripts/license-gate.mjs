#!/usr/bin/env node
// Puerta de licencias OSS (AGENTS.md §9, tarea 9.3). Dos modos:
//   node scripts/license-gate.mjs npm    <archivo.json>   // license-checker --json
//   node scripts/license-gate.mjs dotnet <archivo.json>   // dotnet-project-licenses --json
// REGLA: solo licencias OSI permitidas; desconocida/UNLICENSED/AGPL-propietaria = exit 1.

import { readFileSync } from 'node:fs';

// AGENTS §9 allowlist (SPDX). LGPL solo como librería (sin modificación): se admite
// 2.1/3.0 con sufijos -only/-or-later; AGPL se rechaza SIEMPRE (requiere aprobación explícita).
const ALLOWED_SPDX = new Set([
  'MIT',
  'Apache-2.0',
  'BSD-2-Clause',
  'BSD-3-Clause',
  'ISC',
  'LGPL-2.1-only',
  'LGPL-2.1-or-later',
  'LGPL-3.0-only',
  'LGPL-3.0-or-later',
  'EPL-1.0',
  'EPL-2.0',
  'MPL-2.0',
  '0BSD',
  'Python-2.0',
  'Zlib',
  'PostgreSQL',
]);
// SEC-S08 (auditoría 10.2): lista estricta OSI. Las públicas-domino/no-OSI (Unlicense, CC0,
// CC-BY, OFL) se retiraron: si un transitivo legítimo las exigiera, se documenta excepción
// EXPLÍCITA en plan.md §9 — no se ensancha el gate en silencio.

// Mapa de URL de licencia → SPDX para la salida de dotnet-project-licenses (que no siempre
// trae expresión SPDX). URLs NO mapeadas = desconocida = gate roto (a revisar manualmente).
const URL_TO_SPDX = new Map([
  ['https://opensource.org/licenses/MIT', 'MIT'],
  ['http://opensource.org/licenses/MIT', 'MIT'],
  ['https://www.opensource.org/licenses/MIT', 'MIT'],
  ['https://licenses.nuget.org/MIT', 'MIT'],
  ['https://raw.github.com/dotnet/coreclr/master/LICENSE.TXT', 'MIT'],
  ['http://www.apache.org/licenses/LICENSE-2.0', 'Apache-2.0'],
  ['https://www.apache.org/licenses/LICENSE-2.0', 'Apache-2.0'],
  ['https://aws.amazon.com/apache-2-0/', 'Apache-2.0'],
  ['https://raw.githubusercontent.com/dotnet/aspnetcore/main/LICENSE.txt', 'MIT'],
  ['https://raw.githubusercontent.com/dotnet/runtime/main/LICENSE.TXT', 'MIT'],
  ['https://raw.githubusercontent.com/dotnet/extensions/main/License.txt', 'MIT'],
  ['https://github.com/dotnet/aspnetcore/blob/main/LICENSE.txt', 'MIT'],
  ['https://github.com/dotnet/runtime/blob/main/LICENSE.txt', 'MIT'],
  ['https://github.com/dotnet/roslyn-analyzers/blob/main/LICENSE.txt', 'MIT'],
  ['https://github.com/Swashbuckle/Swashbuckle.AspNetCore/blob/master/LICENSE.md', 'MIT'],
  ['https://github.com/adamhathcock/sharpcompress/blob/master/LICENSE.txt', 'MIT'],
  ['https://licenses.nuget.org/BSD-3-Clause', 'BSD-3-Clause'],
  ['http://www.opensource.org/licenses/bsd-license.php', 'BSD-2-Clause'],
  ['https://opensource.org/licenses/BSD-3-Clause', 'BSD-3-Clause'],
  ['https://opensource.org/licenses/BSD-2-Clause', 'BSD-2-Clause'],
  ['https://www.eclipse.org/legal/epl-2.0', 'EPL-2.0'],
  ['https://www.eclipse.org/org/documents/epl-2.0/EPL-2.0.txt', 'EPL-2.0'],
  ['https://www.mozilla.org/en-US/MPL/2.0/', 'MPL-2.0'],
  ['https://raw.githubusercontent.com/testcontainers/testcontainers-dotnet/develop/LICENSE', 'MIT'],
  ['https://aka.ms/AA1tpij', 'MIT'], // Microsoft MIT shortlink
  ['https://aka.ms/deprecateLicenseUrl', null], // placeholder: desconocida deliberadamente
]);

function isAllowed(spdx) {
  if (!spdx) return false;
  // Expresiones compuestas "(MIT OR Apache-2.0)" / "AND": permitidas si TODOS los términos lo están.
  const terms = spdx
    .replace(/[()]/g, ' ')
    .split(/\s+(?:OR|AND)\s+/i)
    .map((t) => t.trim())
    .filter(Boolean);
  return terms.length > 0 && terms.every((term) => ALLOWED_SPDX.has(term));
}

function normalizeSpdx(raw) {
  if (!raw) return null;
  const value = String(raw).trim();
  if (!value || value === 'UNKNOWN') return null;
  // "MIT AND ISC" → compuesto; cada término se valida en isAllowed.
  return value.replace(/^SPDX:/i, '');
}

const [mode, file] = process.argv.slice(2);
if (!['npm', 'dotnet'].includes(mode) || !file) {
  console.error('uso: node scripts/license-gate.mjs <npm|dotnet> <archivo.json>');
  process.exit(2);
}

// El stdout de dotnet-project-licenses trae prefijo de progreso ("Project Reference(s)
// Analysis...") incluso con --json: se descarta todo lo anterior al primer '[' o '{'.
function parseTolerant(raw) {
  try {
    return JSON.parse(raw);
  } catch {
    const m = raw.match(/^[[{]/m);
    if (m) {
      return JSON.parse(raw.slice(m.index));
    }
    throw new Error('license-gate: el archivo no contiene JSON (ni tolerante).');
  }
}

const data = parseTolerant(readFileSync(file, 'utf8'));
const violations = [];
const entries = [];

if (mode === 'npm') {
  // license-checker --json: { "paquete@1.2.3": { licenses: "MIT", ... } }
  for (const [pkg, info] of Object.entries(data)) {
    entries.push([pkg, normalizeSpdx(info.licenses ?? info.license)]);
  }
} else {
  // dotnet-project-licenses --json: array de objetos; prioriza SPDX sobre URL.
  const rows = Array.isArray(data) ? data : (data.references ?? data.packages ?? []);
  for (const row of rows) {
    const name = row.PackageName ?? row.name ?? row.id ?? '??';
    const version = row.Version ?? row.version ?? '';
    const spdx = row.licenseExpression ?? row.LicenseExpression ?? row.licenses ?? row.SPDX ?? null;
    const url = row.licenseUrl ?? row.LicenseUrl ?? '';
    const resolved = normalizeSpdx(spdx) ?? URL_TO_SPDX.get(String(url).replace(/\/+$/, '')) ?? null;
    entries.push([`${name}@${version}`, resolved === null && spdx == null && url ? `url:${url}` : resolved]);
  }
}

for (const [name, spdx] of entries) {
  if (typeof spdx === 'string' && spdx.startsWith('url:')) {
    violations.push(`${name}: sin SPDX — URL desconocida para el mapeo (${spdx.slice(4)}). Clasificar.`);
  } else if (!isAllowed(spdx)) {
    violations.push(`${name}: licencia no permitida o desconocida (${spdx ?? 'desconocida'}).`);
  }
}

if (violations.length) {
  console.error(`[license-gate] ${mode}: ${violations.length} violación(es):`);
  for (const v of violations) console.error(`  - ${v}`);
  process.exit(1);
}

console.log(`[license-gate] ${mode}: OK — ${entries.length} paquetes dentro de la allowlist AGENTS §9.`);
