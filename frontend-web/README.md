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
  .env.example                   # plantilla VITE_API_BASE_URL (en dev normalmente NO se define: proxy same-origin; BE-10)
  fixtures/swagger.sample.json   # mini OpenAPI 3 con GET /, /health/live, /health/ready (kebab-case)
  scripts/                       # generación/comprobación del api-client (Node ESM, sin deps extra)
  src/
    app/App.tsx                  # providers (React Query v5), error boundary, rutas (react-router 6)
    api-client/
      index.ts                   # createApiClient/resolveApiBaseUrl — única capa HTTP (openapi-fetch; BE-10)
      schema.ts                  # GENERADO (openapi-typescript) — NO editar; regenerar al cambiar el contrato
    components/                  # AppLayout (selector ES/EN visible), ErrorBoundary, LanguageSwitcher
    pages/HomePage.tsx           # pantalla inicial informativa, sin negocio
    i18n/                        # index.ts (ES por defecto) + locales/es.json + locales/en.json
    stores/ui-store.ts           # Zustand (idioma de UI sincronizado con i18next)
    lib/query-client.ts          # fábrica QueryClient
    features/auth/               # identity-auth: api, auth-store (token en memoria), middleware 401,
                                 # LoginForm/LoginPage y bootstrap silencioso de sesión
    test/                        # setup + suites (shell, idioma, boundary, paridad i18n, api-client, auth)
```

## Reglas aplicadas

- **Sin `fetch`/axios suelto**: todo acceso HTTP pasa por `src/api-client` (tipado desde OpenAPI).
- **Sin `any`**: `tsconfig` estricto (`strict`, `noUncheckedIndexedAccess`, `verbatimModuleSyntax`) + ESLint type-aware.
- **i18n ES/EN obligatorio**: keys base de `specs/001` §7 + namespace `auth` de identity-auth; el selector cambia de idioma sin recarga; el test de paridad es espejo del job CI 9.2 (compara sets de keys, ausentes y sobrantes).
- **Sesión web (identity-auth)**: el access token vive SOLO en memoria (Zustand); el refresh token es una cookie httpOnly `SameSite=Strict`. Ante un 401 de ruta protegida el middleware hace un único refresh (single-flight) y reintenta, sin bucles en login/refresh/logout.
- **Cobertura ≥70%** configurada en `vite.config.ts` (excluye `main.tsx` y `api-client/schema.ts` generado).

## URL base de la API (BE-10 — OWASP 10.2, ASVS V9 / MASVS-NETWORK)

`resolveApiBaseUrl()` (en `src/api-client/index.ts`) resuelve el origen de la API desde `import.meta.env.VITE_API_BASE_URL`. Regla de negocio de seguridad, cubierta por tests en `src/test/api-client.test.ts`:

- **Sin variable (o vacía en prod): mismo origen** (base `''`). No se hardcodea `http://localhost:7001`: el bundle de producción no debe contener URLs de desarrollo en texto plano y todas las llamadas remotas van sobre TLS. Las rutas del contrato (`/`, `/health/live`, `/health/ready`, futuro `/api/v1/...`) resuelven contra `window.location.origin`; el despliegue debe exponer la API bajo el mismo origen (proxy) o fijar `VITE_API_BASE_URL=https://…` en el build.
- **Dev (`npm run dev`):** NO definir `VITE_API_BASE_URL`. La sesión exige same-origin (la cookie de refresh es `SameSite=Strict` y el CORS del backend no admite credenciales), así que `vite.config.ts` proxia `/api` y `/health` a `http://localhost:7000` (destino configurable con `VITE_PROXY_TARGET` en el entorno del proceso de Vite, no en `.env.local`). Con `docker compose -f deploy/docker-compose.yml up` basta `npm run dev`. Definir `VITE_API_BASE_URL=http://localhost:7000` es válido para `resolveApiBaseUrl()` pero **no funciona con sesión** (cross-origin sin credenciales); `import.meta.env.DEV` permite `http:` **solo** hacia `localhost`/`127.0.0.1`/`[::1]`.
- **Validación:** se aceptan `https:` y, en dev, `http://` loopback; se rechazan otros `http:`, esquemas peligrosos (`javascript:`, `data:`, `file:`), URLs protocol-relative (`//host`), credenciales en la URL y cadenas no parseables. Rechazo ⇒ **throw en dev** (fail-fast) y **fallback same-origin + `console.error` en prod** (no tumbar la UI por un mal build).

## api-client y CI (tareas 9.x)

- `src/api-client/schema.ts` está **generado desde el fixture** porque el backend está en construcción. Cuando el swagger real esté disponible, regenerar con `npm run generate:api-client` (o `FIXEDFY_SWAGGER_URL`) y commitear; el pipeline es determinista (doble generación = mismo hash).
- **WEB-S09 (determinismo/hash):** `npm run check:api-client` (`scripts/check-api-client.mjs`) ya afirma `sha256(generar(fixture)) == sha256(src/api-client/schema.ts)` y falla con exit 1 si hay deriva; es la comprobación pedida, así que **no se duplica** en un test de Vitest (el generador y `schema.ts` no se tocan). Queda como gate de CI (9.x).
- CI debe añadir: `npm run check:api-client -- --spec http://localhost:7001/swagger/v1/swagger.json` frente a la API del job, o `generate + git diff --exit-code`.
- Versiones fijadas: React 18.3.x (requerido), Vite 8, Vitest 5, ESLint 10, TypeScript 5.9 (TS 7 aún sin soporte en `typescript-eslint` 8.74), react-router 6.30.x, `@tanstack/react-query` 5.108.x, zustand 5.1.x, i18next 27.x + react-i18next 18.x, openapi-typescript 7.13.x + openapi-fetch 0.17.x, react-hook-form 7.92.x, zod 4.6.x + `@hookform/resolvers` 7.0.x (auth). Todas MIT/Apache-2.0 (pendiente `npm license-checker` en CI, tarea 9.3).
- **Nota dev TLS/cookies:** el backend marca la cookie `refreshToken` como `Secure`; Chromium/Firefox la aceptan en `http://localhost` (origen fiable), Safari no está garantizado y con otro host en HTTP no llegará. Como `AddFixedfyCors` no admite credenciales (por diseño), la única vía en dev es same-origin: el proxy de `vite.config.ts` (arriba). En producción el despliegue debe exponer la API bajo el mismo origen (proxy nginx/Kestrel).
