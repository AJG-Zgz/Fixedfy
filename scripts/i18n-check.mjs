#!/usr/bin/env node
// Puerta i18n ES/EN (spec 001 §7/§8, tarea 9.2; ampliada en spec 002 tarea 7.1):
// los sets de claves de cada par ES/EN deben ser IDÉNTICOS — se reportan tanto
// claves AUSENTES como SOBRANTES (AGENTS.md §8: "CI falla si falta traducción";
// el recíproco evita dead keys). Cubre los JSON de web/móvil y los .resx del
// backend (AuthTexts.resx neutral EN vs AuthTexts.es-ES.resx).
// Uso: node scripts/i18n-check.mjs [--negative-test]
//   --negative-test: modo prueba negativa del job (una key sintética debe romperlo);
//                    sale 0 si la inyección rompió el check como toca, 1 si NO lo rompió.
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

const targets = [
  {
    app: 'frontend-web',
    kind: 'json',
    es: 'frontend-web/src/i18n/locales/es.json',
    en: 'frontend-web/src/i18n/locales/en.json',
  },
  {
    app: 'mobile',
    kind: 'json',
    es: 'mobile/src/i18n/locales/es.json',
    en: 'mobile/src/i18n/locales/en.json',
  },
  {
    app: 'backend:AuthTexts',
    kind: 'resx',
    es: 'backend/src/Fixedfy.Api/Resources/AuthTexts.es-ES.resx',
    en: 'backend/src/Fixedfy.Api/Resources/AuthTexts.resx',
  },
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

/**
 * Extrae las entradas `<data name="..."><value>...</value></data>` de un .resx.
 * El esquema XSD de cabecera usa `<xsd:element name="data">`, que este regex no
 * captura (exige `<data ` real), así que solo entran las cadenas de mensajes.
 */
function parseResx(xml) {
  const out = new Map();
  const entry = /<data\s+name="([^"]+)"[^>]*>\s*<value(?:\s[^>]*)?>([\s\S]*?)<\/value>/g;
  let match;
  while ((match = entry.exec(xml)) !== null) {
    const key = match[1];
    // Un valor multilínea se normaliza a una sola línea solo para comparar.
    const value = match[2].replace(/\r?\n\s*/g, ' ').trim();
    out.set(key, value);
  }
  return out;
}

function loadKeys(target, side, mutation = null) {
  const file = path.join(repoRoot, target[side]);
  const raw = readFileSync(file, 'utf8');
  const keys =
    target.kind === 'resx' ? parseResx(raw) : flatten(JSON.parse(raw));

  if (mutation === 'inject') {
    keys.set('__ci_negativa__', 'inyectada');
  }
  return keys;
}

function compare(app, esKeys, enKeys) {
  const missingInEn = [...esKeys.keys()].filter((k) => !enKeys.has(k)).sort();
  const missingInEs = [...enKeys.keys()].filter((k) => !esKeys.has(k)).sort();
  return { app, missingInEn, missingInEs };
}

/** Un .resx con valor vacío es una traducción pendiente aunque la key exista. */
function emptyValues(app, keys) {
  return [...keys.entries()]
    .filter(([, value]) => typeof value === 'string' && value.trim() === '')
    .map(([key]) => key)
    .sort()
    .map((key) => `${app}:${key}`);
}

const negative = process.argv.includes('--negative-test');
let failures = 0;

for (const target of targets) {
  const esKeys = loadKeys(target, 'es');
  const enKeys = loadKeys(target, 'en');
  const results = [compare(target.app, esKeys, enKeys)];

  // La prueba negativa inyecta una key solo en EN: debe aparecer como sobrante.
  if (negative) {
    results.push(
      compare(
        `${target.app} (negativa)`,
        loadKeys(target, 'es'),
        loadKeys(target, 'en', 'inject'),
      ),
    );
  }

  for (const { app, missingInEn, missingInEs } of results) {
    if (missingInEn.length === 0 && missingInEs.length === 0) {
      console.log(`[i18n] OK: ${app} — sets idénticos (${target.kind})`);
      continue;
    }
    failures += 1;
    console.error(`[i18n] DRIFT en ${app}:`);
    if (missingInEn.length) console.error(`  - ausentes en EN: ${missingInEn.join(', ')}`);
    if (missingInEs.length) console.error(`  - ausentes en ES: ${missingInEs.join(', ')}`);
  }

  if (target.kind === 'resx') {
    const empty = emptyValues(target.app, esKeys).concat(emptyValues(target.app, enKeys));
    if (empty.length > 0) {
      failures += 1;
      console.error(`[i18n] VALORES VACÍOS en ${target.app}: ${empty.join(', ')}`);
    }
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
