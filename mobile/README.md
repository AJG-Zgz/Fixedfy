# mobile/ — App móvil de Fixedfy (Expo)

React Native + **Expo SDK 58** (`expo@~58.1.0`, `react-native@0.88.1`, React 19.3) con
**Expo Router** y TypeScript estricto. Creado con `create-expo-app@5.0.0` (plantilla
`default@sdk-58`). El SDK 52.x listado en el plan §9 era solo referencia: se seleccionó
el SDK estable soportado al implementar, según design.md (riesgo "Expo SDK compatible").

## Estructura

```
mobile/
  app/                       # rutas Expo Router
    _layout.tsx              #   shell raíz (Stack + i18n)
    (tabs)/                  #   pestañas: placeholder "Fixedfy" (ES/EN)
  src/
    screens/home-screen.tsx  # pantalla placeholder testeable sin runtime de rutas
    api-client/              # cliente generado: openapi-typescript + openapi-fetch
      schema.ts              #   GENERADO — no editar a mano
      client.ts              #   createApiClient() (fetch suelto prohibido, AGENTS §5)
    session-store/           # ÚNICO acceso permitido a la sesión (ver abajo)
    i18n/                    # i18next + expo-localization; locales/es.json + en.json
  fixtures/swagger.sample.json  # contrato spec 001 §4 (mientras el backend no publique swagger vivo)
  scripts/check-api-client.mjs  # determinismo: regenera 2× y compara SHA-256
  __tests__/                 # Jest (preset jest-expo)
```

## Comandos

| Comando | Qué hace |
|---|---|
| `npm start` | Metro / Expo dev server |
| `npm test` | Jest (idioma inicial, render placeholder, session-store, api-client) |
| `npm run lint` | ESLint flat (eslint-config-expo + `@typescript-eslint/no-explicit-any: error`) |
| `npm run typecheck` | `tsc --noEmit` |
| `npm run generate:api-client` | Regenera `src/api-client/schema.ts` desde el fixture |
| `npm run check:api-client` | Regenera 2× + compara hash con el versionado (puerta CI) |
| `npm run export:smoke` | `expo export --platform android` (smoke de compilación Metro sin interactivo) |

## i18n

6 keys exactas del spec 001 §7 (`app.title`, `common.error.generic`, `common.retry`,
`common.loading`, `health.status.healthy`, `health.status.degraded`), mismo patrón que
`frontend-web`. Idioma inicial: `expo-localization` (BCP-47), **ES por defecto**.

## session-store — regla dura

`src/session-store/index.ts` es la **única** puerta a la sesión. Está prohibido importar
`expo-secure-store`, AsyncStorage o cualquier persistencia de credenciales fuera de este
módulo (AGENTS.md §5). En 001 la implementación es **en memoria** (solo dev/scaffold).

## Fuera de alcance en 001 (llegan con sus specs — NO implementar aquí)

- **Login / tokens / SecureStore real** → spec 002 (Auth).
- **Offline-first (caché SQLite + cola outbox)** → specs futuras de ticketing.
- **Push (`expo-notifications`)** → spec de notificaciones.
- Navegación de negocio (lista/detalle de incidentes, adjuntos).

## Notas de build/entorno

- `openapi-typescript@7.x` declara peer `typescript@^5`; Expo SDK 58 fija TS 6. La
  generación es tooling de desarrollo y se resuelve con `--legacy-peer-deps`
  (documentado en el lockfile); no afecta al bundle de la app.
- Sin secretos en el bundle (MASVS): URLs de API por config; tokens solo vía
  session-store desde 002.
