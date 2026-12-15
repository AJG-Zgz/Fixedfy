import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// El proyecto NO incluye `@types/node` (a evitar: mínima huella de dependencias,
// AGENTS §9). Declaración local y explícita del único fragmento de `process` que
// consume este fichero de configuración (se ejecuta en Node, nunca en el bundle).
declare const process: { readonly env: Record<string, string | undefined> };

// Target del proxy del dev server. Default: API de `deploy/docker-compose.yml`.
// Configurable SOLO vía variable de entorno del proceso de Vite, p. ej.
// `$env:VITE_PROXY_TARGET='http://localhost:7000'; npm run dev` (PowerShell) o
// `VITE_PROXY_TARGET=http://localhost:7000 npm run dev` (bash). NO se lee de
// `.env.local` (eso alimenta `import.meta.env`, no la config del servidor).
const proxyTarget = process.env.VITE_PROXY_TARGET ?? 'http://localhost:7000';

// Config de Vite + Vitest (T7.1/T7.3). La cobertura exige ≥70% sobre src/,
// excluyendo main.tsx (arranque) y el api-client generado (T7.3/AGENTS §5).
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    // ── Proxy del dev server — NO borrar "porque sobra" ────────────────────
    // La sesión web depende de la cookie de refresh `HttpOnly; Secure;
    // SameSite=Strict; Path=/api/v1/auth` del backend, y `AddFixedfyCors` usa
    // una allowlist SIN `AllowCredentials()` (por diseño; no cambiar). Sin
    // credenciales, el navegador jamás enviará esa cookie en peticiones
    // cross-origin 5173→7000, así que en dev la UI SOLO puede funcionar
    // same-origin: el dev server reenvía `/api` y `/health` (el api-client
    // declara rutas desde la raíz del backend según `ApiConventions`:
    // `/api/v1/...`, `/health/live`, `/health/ready`) y `resolveApiBaseUrl()`
    // usa su default same-origin (cadena vacía, SIN definir VITE_API_BASE_URL).
    // Sin rewrite de path: el backend ya sirve bajo esos mismos prefijos.
    // `Secure` sobre `http://localhost` es aceptado por Chromium/Firefox
    // (localhost es origen fiable); Safari NO está garantizado. En producción
    // el mismo origen lo resuelve el despliegue (proxy nginx/Kestrel, ver
    // frontend-web/README.md).
    proxy: {
      '/api': { target: proxyTarget, changeOrigin: true },
      '/health': { target: proxyTarget, changeOrigin: true },
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['src/test/setup.ts'],
    css: false,
    restoreMocks: true,
    coverage: {
      provider: 'v8',
      reporter: ['text', 'json-summary', 'html'],
      reportsDirectory: 'coverage',
      include: ['src/**/*.{ts,tsx}'],
      exclude: [
        'src/main.tsx',
        'src/vite-env.d.ts',
        'src/api-client/schema.ts',
        'src/test/**',
      ],
      thresholds: {
        lines: 70,
        functions: 70,
        branches: 70,
        statements: 70,
      },
    },
  },
});
