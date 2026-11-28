# mobile/

App móvil de Fixedfy: React Native + Expo (Expo Router).

Estructura prevista (spec 001 §6 del plan):

```
mobile/
  app/                       # rutas Expo Router: (tabs)/tickets/[id].tsx, etc.
  src/
    api-client/              # mismo enfoque generado que frontend-web
    session-store/           # ÚNICO acceso permitido a SecureStore
    i18n/                    # es.json + en.json
```

Reglas: `AGENTS.md` §5. Offline-first (cache SQLite + cola outbox) llega con sus specs; en 001 solo scaffold + i18n. Tareas: T8.x de la change.
