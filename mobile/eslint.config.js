const { defineConfig } = require('eslint/config');
const expoConfig = require('eslint-config-expo/flat');
const tsParser = require('@typescript-eslint/parser');
const tsPlugin = require('@typescript-eslint/eslint-plugin');

/**
 * ── MOB-S10 (auditoría OWASP 10.2) ─────────────────────────────────────────
 * session-store como ÚNICA puerta de almacenamiento de sesión (AGENTS.md §5).
 * Antes esta regla era solo un comentario en src/session-store/index.ts y nada
 * impedía importar los módulos de persistencia en otro sitio. Estas dos reglas
 * core de ESLint (cero dependencias nuevas) la convierten en gate automatizado:
 *
 *  - `no-restricted-imports`: static import / re-export / `import type` /
 *    TS import-equals de los módulos de sesión.
 *  - `no-restricted-syntax`: los vectores que la anterior no ve — `require()`
 *    CJS y `import()` dinámico con literal.
 *
 * Override por path: SOLO `src/session-store/**` puede usarlos (bloque de
 * apagado al final; en flat config gana el último bloque que matchea).
 *
 * IMPORTANTE (documentado adrede): `expo-secure-store` y
 * `@react-native-async-storage/async-storage` todavía NO están en
 * package.json (se instalarán con la spec 002, auth real). La regla se
 * configura YA — coincide por nombre de módulo, no por resolución — de modo
 * que el gate protege desde el día que se añadan las dependencias.
 *
 * La puerta es real y se comprueba en cada `npm test` con
 * `__tests__/session-store-lint.test.ts` (ESLint API + lintText con rutas
 * virtuales; si alguien relaja o borra el gate, esa suite falla).
 */
const SESSION_GATE_MODULES = ['expo-secure-store', '@react-native-async-storage/async-storage'];

const SESSION_GATE_MESSAGE =
  'MOB-S10 / AGENTS.md §5: el acceso a almacenamiento de sesión está reservado a src/session-store/**. ' +
  'Importa `@/session-store` y consume la sesión solo a través de `sessionStore`.';

// Regex de fuentes prohibidas (incluidas subrutas) para selectores esquery.
// Dentro de un literal regex de esquery la barra debe ir escapada (`\/`); en
// la cadena JS eso se escribe `\\/` para conservar el backslash literal.
const SESSION_GATE_SOURCE_RE = '/^(expo-secure-store|@react-native-async-storage\\/async-storage)(\\/|$)/';

module.exports = defineConfig([
  expoConfig,
  {
    // Ficheros generados / artefactos: no se lisntan.
    ignores: ['dist/**', '.expo/**', 'src/api-client/schema.ts', 'node_modules/**'],
  },
  {
    files: ['**/*.ts', '**/*.tsx'],
    languageOptions: {
      parser: tsParser,
      parserOptions: { project: ['./tsconfig.json'] },
    },
    plugins: { '@typescript-eslint': tsPlugin },
    rules: {
      // AGENTS.md §5: prohibido `any` en móvil.
      '@typescript-eslint/no-explicit-any': 'error',
      '@typescript-eslint/no-unused-vars': [
        'error',
        { argsIgnorePattern: '^_', varsIgnorePattern: '^_' },
      ],
    },
  },
  {
    // Gate MOB-S10: aplicado a todo el código de la app (ver cabecera arriba).
    files: ['**/*.{js,jsx,mjs,cjs,ts,tsx}'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          paths: SESSION_GATE_MODULES.map((name) => ({ name, message: SESSION_GATE_MESSAGE })),
          patterns: SESSION_GATE_MODULES.map((name) => ({
            group: [`${name}/**`],
            message: SESSION_GATE_MESSAGE,
          })),
        },
      ],
      'no-restricted-syntax': [
        'error',
        {
          // require('expo-secure-store' | '@react-native-async-storage/async-storage'…)
          selector:
            'CallExpression[callee.name="require"]' +
            `[arguments.0.type="Literal"][arguments.0.value=${SESSION_GATE_SOURCE_RE}]`,
          message: SESSION_GATE_MESSAGE,
        },
        {
          // await import('expo-secure-store' | '@react-native-async-storage/async-storage'…)
          selector: `ImportExpression[source.type="Literal"][source.value=${SESSION_GATE_SOURCE_RE}]`,
          message: SESSION_GATE_MESSAGE,
        },
      ],
    },
  },
  {
    // Permitido: la puerta única (única excepción al gate en todo el repo).
    // Aquí se apagan ambas reglas del gate; cualquier otro path queda vetado.
    // Nota: también se apagaría aquí un future `no-restricted-syntax` global
    // para estos ficheros — aceptado a cambio de mantener la excepción en un
    // solo lugar visible.
    files: ['src/session-store/**'],
    rules: {
      'no-restricted-imports': 'off',
      'no-restricted-syntax': 'off',
    },
  },
]);
