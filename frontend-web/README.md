# frontend-web/

Web de Fixedfy: React 18 + TypeScript + Vite.

Estructura prevista (spec 001 §6 del plan):

```
frontend-web/
  src/
    features/<context>/      # components, hooks, api (bounded contexts)
    api-client/              # generado desde /swagger/v1/swagger.json — NO editar a mano
    i18n/                    # es.json + en.json (CI falla si falta traducción)
    providers/               # React Query, Zustand, i18next, error boundary
```

Reglas: `AGENTS.md` §5 (sin `fetch` suelto, sin `any`, todo texto con `t()`). Tareas: T7.x de la change.
