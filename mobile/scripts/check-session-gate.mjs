#!/usr/bin/env node
/**
 * check-session-gate — prueba negativa del gate MOB-S10 (AGENTS.md §5:
 * session-store como ÚNICA puerta a expo-secure-store / AsyncStorage).
 *
 * Mecanismo (el más simple y determinista, cero dependencias nuevas): API de
 * ESLint (`eslint`, devDependency ya instalada) + `lintText()` con RUTAS
 * VIRTUALES `.js`. No se escribe nada en disco: sin residuos, sin interferir
 * con `eslint .` ni `tsc --noEmit`, repetible. (Nota: la API dentro de jest
 * fallaba porque ESLint carga eslint.config.js con dynamic import() y jest
 * levanta cada suite en un `vm` sin ese callback; por eso el check vive en un
 * script de nodo franco y `__tests__/session-store-lint.test.ts` lo ejecuta
 * vía spawnSync, unificando CLI y test bajo el mismo ejecutable.)
 *
 * Comprueba:
 *   1. NEGATIVO — desde fuera de src/session-store/**, los 6 vectores de
 *      import/require de los módulos de sesión producen ≥1 error del gate.
 *      Si alguien relaja o borra la regla de eslint.config.js, esto falla.
 *   2. PERMITIDO — el mismo código dentro de src/session-store/** no genera
 *      violaciones (la excepción por path funciona).
 *
 * Exit 0 = gate OK; exit 1 = gate roto (detalla los fallos).
 */
import path from 'node:path';
import process from 'node:process';
import { ESLint } from 'eslint';

const projectRoot = path.join(import.meta.dirname, '..');

const GATE_RULE_IDS = new Set(['no-restricted-imports', 'no-restricted-syntax']);

const PROBES = [
  { name: "import estático 'expo-secure-store'", code: "import * as SecureStore from 'expo-secure-store';\nvoid SecureStore;\n" },
  { name: "import estático '@react-native-async-storage/async-storage'", code: "import AsyncStorage from '@react-native-async-storage/async-storage';\nvoid AsyncStorage;\n" },
  { name: 'subruta del paquete (import profundo)', code: "import legacy from 'expo-secure-store/legacy';\nvoid legacy;\n" },
  { name: 're-export (export … from)', code: "export { getItemAsync } from 'expo-secure-store';\n" },
  { name: 'require() CJS', code: "const SecureStore = require('expo-secure-store');\nvoid SecureStore;\n" },
  { name: 'import() dinámico', code: "const mod = import('expo-secure-store');\nvoid mod;\n" },
];

async function lintProbe(eslint, code, filePath) {
  const [result] = await eslint.lintText(code, { filePath });
  if (result === undefined) {
    throw new Error(`ESLint no devolvió resultado para ${filePath}`);
  }
  return {
    violations: result.messages.filter((m) => GATE_RULE_IDS.has(m.ruleId)).length,
    fatals: result.messages.filter((m) => m.fatal === true).map((m) => m.message),
  };
}

const eslint = new ESLint({ cwd: projectRoot });
const failures = [];

for (const probe of PROBES) {
  const leak = await lintProbe(eslint, probe.code, 'src/auth/leak-probe.js');
  if (leak.fatals.length > 0) {
    failures.push(`NEGATIVO [${probe.name}]: error de parseo, el probe no llegó al gate: ${leak.fatals.join('; ')}`);
  } else if (leak.violations < 1) {
    failures.push(`NEGATIVO [${probe.name}]: ESLint NO prohibió la fuga fuera de src/session-store/** (0 errores del gate)`);
  }

  const allowed = await lintProbe(eslint, probe.code, 'src/session-store/leak-probe.js');
  if (allowed.fatals.length > 0) {
    failures.push(`PERMITIDO [${probe.name}]: error de parseo dentro de session-store: ${allowed.fatals.join('; ')}`);
  } else if (allowed.violations > 0) {
    failures.push(`PERMITIDO [${probe.name}]: session-store (la puerta única) no debería recibir violaciones del gate (${allowed.violations})`);
  }
}

if (failures.length > 0) {
  console.error('FAIL: el gate MOB-S10 (session-store como única puerta) no está funcionando:');
  for (const failure of failures) console.error(`  - ${failure}`);
  console.error('Revisa los bloques MOB-S10 de eslint.config.js. No los relajes sin aprobación del orquestador.');
  process.exit(1);
}

console.log(`OK: gate MOB-S10 activo — ${PROBES.length} vectores vetados fuera de src/session-store/** y permitidos dentro.`);
process.exit(0);
