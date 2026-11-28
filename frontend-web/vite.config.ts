import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Config de Vite + Vitest (T7.1/T7.3). La cobertura exige ≥70% sobre src/,
// excluyendo main.tsx (arranque) y el api-client generado (T7.3/AGENTS §5).
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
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
