#!/usr/bin/env node
// Puerta i18n ES/EN (spec 001 §7/§8, tarea 9.2): los sets de claves de es.json y en.json
// deben ser IDÉNTICOS por aplicación — se reportan tanto claves AUSENTES como SOBRANTES
// (AGENTS.md §8: "CI falla si falta traducción"; el recíproco evita dead keys).
// Uso: node scripts/i18n-check.mjs [--negative-test]
//   --negative-test: modo prueba negativa del job (una key sintética debe romperlo);
//                    sale 0 si la inyección rompió el check como toca, 1 si NO lo rompió.
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

const targets = [
  { app: 'frontend-web', es: 'frontend-web/src/i18n/locales/es.json', en: 'frontend-web/src/i18n/locales/en.json' },
  { app: 'mobile', es: 'mobile/src/i18n/locales/es.json', en: 'mobile/src/i18n/locales/en.json' },
];

/** Aplana un objeto JSON anidado a claves punteadas (hojas = strings o arrays). */
function flatten(value, prefix = '', out = new Map()) {
  if (value !== null && typeof value === 'object' && !Array.isArray(value)) {
    for (const [key, child] of Object.entries(value)) {
      flatten(child, prefix ? `${prefix}.${key}` : key, out);
    }
  } else {
    out.set(prefix, value);
  }
  return out;
}

function loadKeys(relPath, mutation = null) {
  const file = path.join(repoRoot, relPath);
  const parsed = JSON.parse(readFileSync(file, 'utf8'));
  if (mutation === 'inject') parsed.common = { ...(parsed.common ?? {}), '__ci_negativa__': 'inyectada' };
  return flatten(parsed);
}

function compare(app, esKeys, enKeys) {
  const missingInEn = [...esKeys.keys()].filter((k) => !enKeys.has(k)).sort();
  const missingInEs = [...enKeys.keys()].filter((k) => !esKeys.has(k)).sort();
  return { app, missingInEn, missingInEs };
}

const negative = process.argv.includes('--negative-test');
let failures = 0;

for (const target of targets) {
  const results = [
    compare(target.app, loadKeys(target.es), loadKeys(target.en)),
    // La prueba negativa inyecta una key solo en EN: debe aparecer como sobrante.
    ...(negative
      ? [compare(`${target.app} (negativa)`, loadKeys(target.es), loadKeys(target.en, 'inject'))]
      : []),
  ];

  for (const { app, missingInEn, missingInEs } of results) {
    if (missingInEn.length === 0 && missingInEs.length === 0) {
      console.log(`[i18n] OK: ${app} — sets idénticos (${results.length})`);
      continue;
    }
    failures += 1;
    console.error(`[i18n] DRIFT en ${app}:`);
    if (missingInEn.length) console.error(`  - ausentes en en.json: ${missingInEn.join(', ')}`);
    if (missingInEs.length) console.error(`  - ausentes en es.json: ${missingInEs.join(', ')}`);
  }
}

if (negative) {
  // Modo prueba negativa: el job SOLO pasa si la inyección detectó drift (exit!=0 normal).
  if (failures > 0) {
    console.log('[i18n] prueba negativa OK: una key inventada rompe el job.');
    process.exit(0);
  }
  console.error('[i18n] prueba negativa FALLÓ: la key inyectada NO rompió el check.');
  process.exit(1);
}

process.exit(failures > 0 ? 1 : 0);
