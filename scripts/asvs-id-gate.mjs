#!/usr/bin/env node
// Puerta de EXISTENCIA de IDs OWASP (spec 004 identity-2fa-rgpd, tarea CI-01/T14):
// todo ID de ASVS 5.0.0 / MASVS v2 / MASWE citado en `openspec/**/asvs-id-mapping.md`
// (filas CONFIRMADO) o en `openspec/**/design.md` + `openspec/**/spec.md` (prosa)
// SHALL existir en las fuentes oficiales vendidas bajo `scripts/data/` (ver su README
// con URL + tag/commit + fecha de captura). Regla de la baseline §2: nunca citar IDs
// de memoria; prohibido reutilizar numeración de ASVS 4.x.
//
// LIMITACIÓN IMPORTANTE (el job NO declara conformidad): este gate valida SOLO que el
// ID existe en el estándar citado. Que un ID exista NO implica que el control esté
// implementado ni que la aplicación cumpla ASVS L2 / MAS-L2+P; la conformidad la
// evalúa la auditoría (AUD-01) con evidencia, y lo dinámico queda en
// PENDING_DYNAMIC_TEST (baseline §7).
//
// Uso: node scripts/asvs-id-gate.mjs [--negative-test]
//   --negative-test: modo prueba negativa del job (IDs sintéticos deben romperlo);
//                    sale 0 si la inyección rompió el gate como toca, 1 si NO lo rompió.
// Sin dependencias externas: Node 22 + stdlib (mismo patrón que scripts/i18n-check.mjs).
import { readFileSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

// ---------------------------------------------------------------------------
// Descubrimiento de ficheros
// ---------------------------------------------------------------------------

/** Recorre el árbol y devuelve las rutas de ficheros cuyo nombre coincide. */
function collect(dir, name, out = []) {
  let entries;
  try {
    entries = readdirSync(dir, { withFileTypes: true });
  } catch {
    return out; // directorio inexistente: nada que recorrer
  }
  for (const entry of entries.sort((a, b) => a.name.localeCompare(b.name))) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) collect(full, name, out);
    else if (entry.isFile() && entry.name === name) out.push(full);
  }
  return out;
}

const openspecDir = path.join(repoRoot, 'openspec');
const mappingFiles = collect(openspecDir, 'asvs-id-mapping.md');
// El escaneo de prosa cubre design.md de todo openspec/ y spec.md de openspec/specs/
// y openspec/changes/**/specs/, EXCEPTO los cambios ARCHIVADOS
// (openspec/changes/archive/**): son artefactos históricos congelados cuyos IDs
// sin contrastar ya están marcados 🔵 NEEDS_VERIFICATION y los contrasta AUD-01
// (el gate es de existencia y protegería artefactos presentes/futuros, no reescritura
// de historia). DECISIÓN CI-01/T14, documentada en el informe: si se corrige un
// mapping/archivo antiguo, quitar esta exclusión para re-incluirlo.
const isArchived = (file) => /[\\/]openspec[\\/]changes[\\/]archive[\\/]/.test(file);
const proseFiles = [
  ...collect(openspecDir, 'design.md'),
  ...collect(openspecDir, 'spec.md'),
].filter((f) => !mappingFiles.includes(f) && !isArchived(f));

// ---------------------------------------------------------------------------
// Fuentes oficiales vendidas (scripts/data — ver scripts/data/README.md)
// ---------------------------------------------------------------------------

/** Parser CSV minimalista con soporte de campos entrecomillados (RFC 4180 básico). */
function parseCsv(text) {
  const rows = [];
  let row = [];
  let field = '';
  let quoted = false;
  for (let i = 0; i < text.length; i += 1) {
    const ch = text[i];
    if (quoted) {
      if (ch === '"') {
        if (text[i + 1] === '"') { field += '"'; i += 1; } else quoted = false;
      } else field += ch;
    } else if (ch === '"') quoted = true;
    else if (ch === ',') { row.push(field); field = ''; }
    else if (ch === '\n' || ch === '\r') {
      if (ch === '\r' && text[i + 1] === '\n') i += 1;
      row.push(field); field = '';
      if (row.length > 1 || row[0] !== '') rows.push(row);
      row = [];
    } else field += ch;
  }
  if (field !== '' || row.length > 0) { row.push(field); rows.push(row); }
  return rows;
}

function loadAsvs() {
  const file = path.join(repoRoot, 'scripts/data/asvs/OWASP_Application_Security_Verification_Standard_5.0.0_en.csv');
  const rows = parseCsv(readFileSync(file, 'utf8'));
  const [header, ...data] = rows;
  const col = (name) => header.indexOf(name);
  const cChapter = col('chapter_id');
  const cSection = col('section_id');
  const cReq = col('req_id');
  const cDesc = col('req_description');
  if (cChapter < 0 || cSection < 0 || cReq < 0) {
    throw new Error(`[asvs-id-gate] CSV ASVS: cabecera inesperada: ${header.join('|')}`);
  }
  const chapters = new Set();
  const sections = new Set();
  const reqs = new Map(); // req_id → descripción (para mensajes)
  for (const r of data) {
    chapters.add(r[cChapter]);
    sections.add(r[cSection]);
    reqs.set(r[cReq], r[cDesc]);
  }
  // Anti-falso-verde: la fuente vendida debe parecerse al estándar real (345 requisitos).
  if (reqs.size < 300) {
    throw new Error(`[asvs-id-gate] Fuente ASVS sospechosa: solo ${reqs.size} requisitos (esperado ≥300).`);
  }
  return { chapters, sections, reqs };
}

function loadMasvs() {
  const dir = path.join(repoRoot, 'scripts/data/masvs/controls');
  const controls = new Map(); // ID control → título (línea "## Control")
  const categories = new Set();
  for (const file of readdirSync(dir)) {
    const m = file.match(/^(MASVS-[A-Z]+)-(\d+)\.md$/);
    if (!m) continue;
    const text = readFileSync(path.join(dir, file), 'utf8');
    const t = text.match(/^## Control\s*\n\s*\n\s*(.+)$/m);
    controls.set(`${m[1]}-${m[2]}`, t ? t[1].trim() : '');
    categories.add(m[1]);
  }
  // Anti-falso-verde: MASVS v2.1.0 tiene 24 controles en 8 categorías.
  if (controls.size < 20 || categories.size < 8) {
    throw new Error(`[asvs-id-gate] Fuente MASVS sospechosa: ${controls.size} controles / ${categories.size} categorías (esperado ≥20 / ≥8).`);
  }
  return { controls, categories };
}

function loadMaswe() {
  const root = path.join(repoRoot, 'scripts/data/maswe/weaknesses');
  const weaknesses = new Map(); // ID MASWE → categoría (nombre del directorio padre)
  const stack = [root];
  while (stack.length > 0) {
    const dir = stack.pop();
    for (const e of readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, e.name);
      if (e.isDirectory()) stack.push(full);
      else if (e.isFile()) {
        const m = e.name.match(/^(MASWE-\d{4})\.md$/);
        if (m) weaknesses.set(m[1], path.basename(dir));
      }
    }
  }
  // Anti-falso-verde: el listado oficial a 2026-12-08 tiene ~78 debilidades.
  if (weaknesses.size < 50) {
    throw new Error(`[asvs-id-gate] Fuente MASWE sospechosa: solo ${weaknesses.size} debilidades (esperado ≥50).`);
  }
  return { weaknesses };
}

// ---------------------------------------------------------------------------
// Validadores de IDs
// ---------------------------------------------------------------------------

/** Un ID ASVS citado existe si es capítulo (Vn), sección (Vn.n) o requisito (Vn.n.n).
 *  Los sufijos ".x" de prosa ("V7.2.x") se normalizan al nivel anterior. */
function asvsExists(id, asvs) {
  const norm = id.replace(/\.x$/i, '');
  if (/^V\d+$/.test(norm)) return asvs.chapters.has(norm);
  if (/^V\d+\.\d+$/.test(norm)) return asvs.sections.has(norm);
  if (/^V\d+\.\d+\.\d+$/.test(norm)) return asvs.reqs.has(norm);
  return false;
}

const RE_ASVS = /\bV\d+(?:\.\d+)*(?:\.x)?\b/g;
const RE_MASVS = /\bMASVS-[A-Z]+(?:-\d+)?\b/g;
const RE_MASWE = /\bMASWE-\d{4}\b/g;

function validateIdsInText(text, file, asvs, masvs, maswe, violations) {
  for (const m of text.matchAll(RE_ASVS)) {
    const id = m[0];
    if (!asvsExists(id, asvs)) violations.push(`${file}: ID ASVS "${id}" NO existe en ASVS 5.0.0 vendido (capítulos/secciones/requisitos).`);
  }
  for (const m of text.matchAll(RE_MASVS)) {
    const id = m[0];
    const ok = masvs.controls.has(id) || masvs.categories.has(id);
    if (!ok) violations.push(`${file}: ID MASVS "${id}" NO existe en MASVS v2 vendido (ni control ni categoría).`);
  }
  for (const m of text.matchAll(RE_MASWE)) {
    const id = m[0];
    if (!maswe.weaknesses.has(id)) violations.push(`${file}: ID MASWE "${id}" NO existe en el listado MASWE vendido.`);
  }
}

// ---------------------------------------------------------------------------
// Parseo de tablas de asvs-id-mapping.md
// ---------------------------------------------------------------------------

const VALID_STATES = new Set(['CONFIRMADO', 'PENDIENTE', 'N-A']);

/** Divide una fila de tabla markdown en celdas recortadas (sin bordes). */
function splitRow(line) {
  return line.trim().replace(/^\|/, '').replace(/\|$/, '').split('|').map((c) => c.trim());
}

function isTableRow(line) {
  return line.trim().startsWith('|') && line.trim().endsWith('|');
}

function parseMapping(file, text) {
  const rows = [];
  let hasEstadoColumn = false;
  for (const line of text.split(/\r?\n/)) {
    if (!isTableRow(line)) continue;
    const cells = splitRow(line);
    if (cells[cells.length - 1] === 'Estado') hasEstadoColumn = true; // cabecera del formato nuevo
    if (cells.some((c) => /^-{2,}$/.test(c))) continue; // separador |---|---|
    if (cells[cells.length - 1] === 'Estado') continue; // cabecera
    rows.push({ file, cells });
  }
  return { rows, hasEstadoColumn };
}

function validateMappingRow(row, asvs, masvs, maswe, violations) {
  const { file, cells } = row;
  const where = (extra) => `${file}: fila de mapping [${cells[0] ?? '?'}]${extra ? ` (${extra})` : ''}`;
  const estado = cells[cells.length - 1];
  if (!VALID_STATES.has(estado)) {
    violations.push(`${where()}: estado inválido "${estado}" — solo se admiten CONFIRMADO, PENDIENTE o N-A.`);
    return;
  }
  if (estado === 'PENDIENTE') {
    violations.push(`${where()}: control PENDIENTE — rellena el ID desde la fuente vendida (scripts/data/, ver scripts/data/README.md) y márcalo CONFIRMADO o N-A con justificación.`);
    return;
  }
  if (estado === 'N-A') {
    // N-A solo se admite con justificación explícita en la fila (palabra "justific").
    const justified = cells.some((c) => /justific/i.test(c));
    if (!justified) violations.push(`${where()}: estado N-A sin justificación — la fila debe contener el término "justificaci..." explicando por qué no aplica.`);
  }
  // Un ID de un solo carácter tipo "V2" en prose normal no entra aquí: solo se
  // validan patrones completos. IDs válidos en CUALQUIER celda de la fila.
  const text = cells.join(' | ');
  validateIdsInText(text, where(''), asvs, masvs, maswe, violations);
  // CONFIRMADO exige al menos un ID (de cualquier estándar) en la fila.
  const hasId = RE_ASVS.test(text) || RE_MASVS.test(text) || RE_MASWE.test(text);
  RE_ASVS.lastIndex = 0; RE_MASVS.lastIndex = 0; RE_MASWE.lastIndex = 0;
  if (estado === 'CONFIRMADO' && !hasId) {
    violations.push(`${where()}: fila CONFIRMADO sin ningún ID ASVS/MASVS/MASWE.`);
  }
}

// ---------------------------------------------------------------------------
// Análisis
// ---------------------------------------------------------------------------

function analyze(mappings, prose, asvs, masvs, maswe) {
  const violations = [];
  const skipped = [];
  for (const { file, text } of mappings) {
    const { rows, hasEstadoColumn } = parseMapping(file, text);
    if (!hasEstadoColumn) {
      // Formato legacy (p. ej. mapping de 003 con columnas de "Confianza" 🔵/🟢 y sin
      // columna Estado): sus IDs están auto-declarados NEEDS_VERIFICATION, no son citas
      // contrastadas. Se omite del gate (no rompe CI) y se registra como aviso; la
      // migración al formato CONFIRMADO/PENDIENTE/N-A es del orquestador/AUD-01.
      skipped.push(file);
      continue;
    }
    if (rows.length === 0) {
      violations.push(`${file}: sin filas de tabla parseadas — el gate no puede validar nada (anti-falso-verde).`);
      continue;
    }
    for (const row of rows) validateMappingRow(row, asvs, masvs, maswe, violations);
  }
  for (const { file, text } of prose) {
    validateIdsInText(text, file, asvs, masvs, maswe, violations);
  }
  return { violations, skipped };
}

function readAll(files) {
  return files.map((file) => ({ file: path.relative(repoRoot, file).replaceAll('\\', '/'), text: readFileSync(file, 'utf8') }));
}

// ---------------------------------------------------------------------------

const negative = process.argv.includes('--negative-test');

let asvs;
let masvs;
let maswe;
try {
  asvs = loadAsvs();
  masvs = loadMasvs();
  maswe = loadMaswe();
} catch (err) {
  console.error(err.message);
  console.error('[asvs-id-gate] Las fuentes vendidas en scripts/data/ son necesarias (ver scripts/data/README.md).');
  process.exit(1);
}

const mappings = readAll(mappingFiles);
const prose = readAll(proseFiles);

if (!negative && mappings.length === 0) {
  console.error('[asvs-id-gate] No se encontró ningún openspec/**/asvs-id-mapping.md (anti-falso-verde).');
  process.exit(1);
}

const { violations, skipped } = analyze(mappings, prose, asvs, masvs, maswe);

if (negative) {
  // Prueba negativa (patrón i18n-check): fixtures EN MEMORIA — nunca se toca el
  // mapping real del repo. Debe detectar: fila PENDIENTE, ID ASVS inventado,
  // ID MASVS inventado, ID MASWE inventado y cita en prosa de design inventada.
  const fakeMapping = {
    file: '(negativa) mapping sintético',
    text: [
      '| # | Control | ID | Nombre | Estado |',
      '|---|---|---|---|---|',
      '| 1 | Control inventado con ID inexistente | V99.9.9, MASVS-FAKE-9, MASWE-9999 | inventado | CONFIRMADO |',
      '| 2 | Control sintético aún sin contrastar | V6.3.3 | inventado | PENDIENTE |',
      '| 3 | Control no aplicable | — | — | N-A |',
    ].join('\n'),
  };
  const fakeProse = {
    file: '(negativa) design sintético',
    text: 'Referencias de memoria: ASVS V8.8.8, MASVS-BOGUS-7 y MASWE-7777.',
  };
  const { violations: fake } = analyze([fakeMapping], [fakeProse], asvs, masvs, maswe);
  const sentinels = ['V99.9.9', 'MASVS-FAKE-9', 'MASWE-9999', 'PENDIENTE', 'N-A sin justificación', 'V8.8.8', 'MASVS-BOGUS-7', 'MASWE-7777'];
  const missed = sentinels.filter((s) => !fake.some((v) => v.includes(s)));
  for (const v of fake) console.log(`  [asvs-id-gate] detectado: ${v}`);
  if (missed.length === 0) {
    console.log('[asvs-id-gate] prueba negativa OK: los IDs sintéticos y los estados ilegales rompieron el gate.');
    process.exit(0);
  }
  console.error(`[asvs-id-gate] prueba negativa FALLÓ: la inyección NO rompió el gate para: ${missed.join(', ')}`);
  process.exit(1);
}

console.log(`[asvs-id-gate] Fuentes vendidas: ASVS ${asvs.reqs.size} requisitos · MASVS ${masvs.controls.size} controles / ${masvs.categories.size} categorías · MASWE ${maswe.weaknesses.size} debilidades.`);
console.log(`[asvs-id-gate] Escaneados ${mappings.length} mapping(s) y ${prose.length} fichero(s) de prosa (design/spec; cambios archivados excluidos por decisión CI-01/T14).`);
for (const s of skipped) console.warn(`[asvs-id-gate] OMITIDO (formato legacy, sin columna Estado — migrar a CONFIRMADO/PENDIENTE/N-A): ${s}`);

if (violations.length > 0) {
  console.error(`[asvs-id-gate] ${violations.length} violación(es) — IDs no contrastados o estados ilegales:`);
  for (const v of violations) console.error(`  - ${v}`);
  console.error('[asvs-id-gate] Recordatorio: el gate valida EXISTENCIA del ID, no cumplimiento ASVS/MASVS.');
  process.exit(1);
}

console.log('[asvs-id-gate] OK — todos los IDs citados existen en las fuentes oficiales vendidas; ninguna fila PENDIENTE.');
process.exit(0);
