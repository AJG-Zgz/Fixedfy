# frontend-web/

Web de Fixedfy: **React 18 + TypeScript estricto + Vite** (spec 001, tareas T7.1–T7.3).

## Comandos

| Comando | Descripción |
|---|---|
| `npm install` | Dependencias (lockfile congelado en `package-lock.json`) |
| `npm run dev` | Vite dev server en `http://localhost:5173` |
| `npm run build` | `tsc --noEmit` + build de producción (verificación T7.1) |
| `npm test` | Vitest + @testing-library/react con umbral de cobertura **≥70%** sobre `src/` |
| `npm run lint` | ESLint 9 flat + `@typescript-eslint` estricto (type-aware) + react-hooks |
| `npm run generate:api-client` | Genera `src/api-client/schema.ts` desde el swagger real (`http://localhost:7001/swagger/v1/swagger.json` por defecto; env `FIXEDFY_SWAGGER_URL` o `--spec <url|ruta>`) |
| `npm run generate:api-client:sample` | Ídem contra `fixtures/swagger.sample.json` (modo determinista sin backend) |
| `npm run check:api-client` | Regenera y compara hash sha256 con el fichero commitado; falla si hay drift (espejo del job CI 9.x) |

## Estructura (lo que hay; AGENTS.md §5)

```
frontend-web/
  fixtures/swagger.sample.json   # mini OpenAPI 3 con GET /, /health/live, /health/ready (kebab-case)
  scripts/                       # generación/comprobación del api-client (Node ESM, sin deps extra)
  src/
    app/App.tsx                  # providers (React Query v5), error boundary, rutas (react-router 6)
    api-client/
      index.ts                   # createApiClient(baseUrl, fetch?) — única capa HTTP (openapi-fetch)
      schema.ts                  # GENERADO (openapi-typescript) — NO editar; regenerar al cambiar el contrato
    components/                  # AppLayout (selector ES/EN visible), ErrorBoundary, LanguageSwitcher
    pages/HomePage.tsx           # pantalla inicial informativa, sin negocio
    i18n/                        # index.ts (ES por defecto) + locales/es.json + locales/en.json
    stores/ui-store.ts           # Zustand (idioma de UI sincronizado con i18next)
    lib/query-client.ts          # fábrica QueryClient
    features/                    # carpeta para bounded contexts futuros (sin negocio en 001)
    test/                        # setup + suites (shell, cambio de idioma, boundary, paridad i18n, api-client)
```

## Reglas aplicadas

- **Sin `fetch`/axios suelto**: todo acceso HTTP pasa por `src/api-client` (tipado desde OpenAPI).
- **Sin `any`**: `tsconfig` estricto (`strict`, `noUncheckedIndexedAccess`, `verbatimModuleSyntax`) + ESLint type-aware.
- **i18n ES/EN obligatorio**: exactamente las 6 keys de `specs/001` §7; el selector cambia de idioma sin recarga; el test de paridad es espejo del job CI 9.2 (compara sets de keys, ausentes y sobrantes).
- **Cobertura ≥70%** configurada en `vite.config.ts` (excluye `main.tsx` y `api-client/schema.ts` generado).

## api-client y CI (tareas 9.x)

- `src/api-client/schema.ts` está **generado desde el fixture** porque el backend está en construcción. Cuando el swagger real esté disponible, regenerar con `npm run generate:api-client` (o `FIXEDFY_SWAGGER_URL`) y commitear; el pipeline es determinista (doble generación = mismo hash).
- CI debe añadir: `npm run check:api-client -- --spec http://localhost:7001/swagger/v1/swagger.json` frente a la API del job, o `generate + git diff --exit-code`.
- Versiones fijadas: React 18.3.x (requerido), Vite 8, Vitest 5, ESLint 10, TypeScript 5.9 (TS 7 aún sin soporte en `typescript-eslint` 8.74), react-router 6.30.x, `@tanstack/react-query` 5.108.x, zustand 5.1.x, i18next 27.x + react-i18next 18.x, openapi-typescript 7.13.x + openapi-fetch 0.17.x. Todas MIT/Apache-2.0 (pendiente `npm license-checker` en CI, tarea 9.3).
