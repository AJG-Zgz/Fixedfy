# src/features/

Carpetas por bounded context (AGENTS.md §5). Cada contexto tiene su carpeta
`features/<context>/` con `components/`, `pages/`, `api/` y estado, y consume
**exclusivamente** `src/api-client` (nunca `fetch` suelto).

## Implementado

- `auth/` — identity-auth (spec 002, tareas 5.1–5.5):
  - `api/auth-api.ts`: `login`, `refresh`, `logout` tipados sobre el cliente
    generado, con `credentials: 'include'` para la cookie httpOnly.
  - `api/auth-middleware.ts`: Bearer en memoria, un único refresh ante 401 de
    ruta protegida y reintento; login/refresh/logout quedan excluidos (anti-bucle).
  - `auth-store.ts`: Zustand con `accessToken` SOLO en memoria y estados
    `anonymous | authenticating | authenticated`.
  - `AuthProvider.tsx`: refresh silencioso de arranque (un intento) y redirect
    a `/login` cuando la sesión expira.
  - `components/LoginForm.tsx` y `pages/LoginPage.tsx`: RHF + zod, errores
    ProblemDetails traducidos y a11y (labels, `aria-invalid`, foco en el error).

El shell de la spec 001 sigue en `src/app/`, `src/components/` y `src/pages/`.
