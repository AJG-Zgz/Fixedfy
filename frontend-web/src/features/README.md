# src/features/

Carpetas por bounded context (AGENTS.md §5): cuando lleguen las specs
funcionales (005 ticketing, 002 auth…), cada contexto tendrá su carpeta
`features/<context>/` con `components/`, `hooks/` y consultas React Query
que consuman **exclusivamente** `src/api-client` (nunca `fetch` suelto).

En la spec 001 no hay negocio: el shell vive en `src/app/`,
`src/components/` y `src/pages/`.
