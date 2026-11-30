/**
 * MOB-S10 — Prueba negativa del gate "session-store como única puerta"
 * (auditoría OWASP 10.2 / AGENTS.md §5).
 *
 * El gate real vive en `eslint.config.js` (bloques MOB-S10):
 * `no-restricted-imports` + `no-restricted-syntax` vetan `expo-secure-store`
 * y `@react-native-async-storage/async-storage` en TODO el proyecto salvo
 * `src/session-store/**` (override por path). Ambos paquetes aún NO están en
 * package.json (entran con la spec 002, auth real); la regla coincide por la
 * cadena de la fuente del import, no por resolución, así que protege desde el
 * día que se instalen.
 *
 * Esta suite delega en `scripts/check-session-gate.mjs`, que ejecuta la API
 * de ESLint sobre probes VIRTUALES (lintText, sin tocar disco): 6 vectores
 * (import estático de ambos paquetes, subruta, re-export, require() CJS e
 * import() dinámico) deben ERROR fuera de session-store y OK dentro. Si
 * alguien relaja o borra la regla, el script sale con código ≠ 0 y `npm test`
 * falla → la regla deja de ser decorativa.
 *
 * ¿Por qué spawnSync al script y no la API de ESLint in-process? Porque jest
 * (jest-expo) corre cada suite en un `vm` de Node sin callback de dynamic
 * import, y ESLint 9 carga eslint.config.js precisamente con dynamic import
 * ("A dynamic import callback was invoked without --experimental-vm-modules").
 * Ejecutarlo con el nodo franco garantiza ADEMÁS que CLI (`eslint .`) y test
 * usan el mismo binario/resolución. Cero dependencias nuevas: `eslint` y
 * `node:child_process` ya estaban en el árbol.
 */
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import process from 'node:process';

// Arrancar node + cargar la cadena de configs de expo puede tardar en máquinas frías.
jest.setTimeout(120_000);

describe('MOB-S10: gate ESLint de session-store (AGENTS.md §5)', () => {
  it('vetar expo-secure-store/AsyncStorage fuera de src/session-store/** y permitirlos dentro', () => {
    const projectRoot = process.cwd(); // `npm test` corre desde mobile/
    const script = path.join(projectRoot, 'scripts', 'check-session-gate.mjs');
    const result = spawnSync(process.execPath, [script], {
      cwd: projectRoot,
      encoding: 'utf8',
    });

    if (result.error !== undefined || result.status !== 0) {
      throw new Error(
        `check-session-gate.mjs falló (exit=${String(result.status)}):\n${result.stdout ?? ''}\n${result.stderr ?? ''}`,
      );
    }
    expect(result.stdout).toContain('OK: gate MOB-S10 activo');
  });
});
