/// <reference types="vite/client" />

interface ImportMetaEnv {
  /**
   * URL base de la API. Ausente => mismo origen de la app (BE-10; ver el
   * bloque de documentación de `src/api-client/index.ts`). Solo https:, o
   * http hacia localhost/127.0.0.1/[::1] en desarrollo; se valida en
   * `resolveApiBaseUrl()`. Dev: copiar `.env.example` a `.env.local`.
   */
  readonly VITE_API_BASE_URL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
