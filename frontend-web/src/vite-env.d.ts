/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** URL base de la API (default dev: http://localhost:7001). */
  readonly VITE_API_BASE_URL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
