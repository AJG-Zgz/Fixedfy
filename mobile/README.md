# mobile/ — App móvil de Fixedfy (Expo)

React Native + **Expo SDK 58** (`expo@~58.1.0`, `react-native@0.88.1`, React 19.3) con
**Expo Router** y TypeScript estricto. Creado con `create-expo-app@5.0.0` (plantilla
`default@sdk-58`). El SDK 52.x listado en el plan §9 era solo referencia: se seleccionó
el SDK estable soportado al implementar, según design.md (riesgo "Expo SDK compatible").

## Estructura

```
mobile/
  app/                       # rutas Expo Router
    _layout.tsx              #   shell raíz (Stack + i18n + SessionProvider/SessionGate)
    login.tsx                #   ruta /login (pantalla en src/screens/login-screen.tsx)
    (tabs)/                  #   pestañas: placeholder "Fixedfy" (ES/EN)
  src/
    screens/home-screen.tsx  # pantalla placeholder testeable sin runtime de rutas
    screens/login-screen.tsx # formulario email/password (RHF + zod) y errores por code
    features/auth/           # composición de sesión: api, errores, eventos, provider/gate
    api-client/              # cliente generado: openapi-typescript + openapi-fetch
      schema.ts              #   GENERADO — no editar a mano
      client.ts              #   createApiClient(): Bearer + 401→refresh→1 reintento
      config.ts              #   baseUrl validada (expo-constants / EXPO_PUBLIC_API_BASE_URL)
      session-bridge.ts      #   puente api-client ↔ sesión (sin ciclo de imports)
    session-store/           # ÚNICO acceso permitido a la sesión (expo-secure-store)
    i18n/                    # i18next + expo-localization; locales/es.json + en.json
  fixtures/swagger.sample.json  # contrato (incluye /api/v1/auth/*)
  scripts/check-api-client.mjs  # determinismo: regenera 2× y compara SHA-256
  __tests__/                 # Jest (preset jest-expo)
```

## Comandos

| Comando | Qué hace |
|---|---|
| `npm start` | Metro / Expo dev server |
| `npm test` | Jest (i18n, placeholder, login, session-store, api-client, gate MOB-S10, ticketing/adjuntos y purga MOB-001) |
| `npm run lint` | ESLint flat (eslint-config-expo + `@typescript-eslint/no-explicit-any: error`) |
| `npm run typecheck` | `tsc --noEmit` |
| `npm run generate:api-client` | Regenera `src/api-client/schema.ts` desde el fixture |
| `npm run check:api-client` | Regenera 2× + compara hash con el versionado (puerta CI) |
| `npm run export:smoke` | `expo export --platform android` (smoke de compilación Metro sin interactivo) |

## i18n

Keys de spec 001 §7 (`app.title`, `common.error.generic`, `common.retry`,
`common.loading`, `health.status.healthy`, `health.status.degraded`) más el namespace
`auth` de spec 002 (mismas keys que `frontend-web`, con los 12 códigos de error
ProblemDetails). Mismo patrón que `frontend-web`. Idioma inicial: `expo-localization`
(BCP-47), **ES por defecto**.

## session-store — regla dura

`src/session-store/index.ts` es la **única** puerta a la sesión. Está prohibido importar
`expo-secure-store`, AsyncStorage o cualquier persistencia de credenciales fuera de este
módulo (AGENTS.md §5, gate ESLint MOB-S10).

- Solo se persiste el **access token** en Keychain (iOS) / Keystore (Android) mediante
  `expo-secure-store`, con caché en memoria para no golpear el almacén en cada request.
- El **refresh token nunca está en JS**: vive en la cookie httpOnly `refreshToken`;
  `refresh()` hace `POST /api/v1/auth/refresh` con `credentials: 'include'` a través de
  un refresher registrado por `src/features/auth` (rompe el ciclo de imports).
- `createInMemorySessionStore()` y un adaptador de almacenamiento inyectable permiten
  testear sin Keychain real (`expo-secure-store` está mockeado en `jest.setup.ts`).

## Almacenamiento local: adjuntos y backup del SO (spec 017)

### MOB-001 — purga de adjuntos al cambiar de sesión

El contenido de los adjuntos se materializa en `Paths.cache`
(`attachment-transfer.saveToCache`). Es caché privada de la app, **pero el cierre
de sesión no borra disco por sí solo**: `signOut`/`onSessionExpired` limpian
`sessionStore` y la caché de consultas (`TicketingQueryCache.syncSession`). Por
eso la misma transición de sesión que purga las consultas arrastra
`purgeAttachmentCache()` (en `ticketing-context.tsx`; MASVS-STORAGE-1):

- **Registro exacto**: cada nombre que el módulo escribe queda en un `Set` en
  memoria (se registra ANTES de escribir, para cubrir escrituras parciales) y se
  borra primero.
- **Barrido por namespace**: además se lista `Paths.cache` y se elimina solo lo
  que tiene la forma exacta de `safeCacheFileName`
  (`isAttachmentCacheFileName`: dos tokens saneados unidos por `--`). Cubre los
  huérfanos de un proceso anterior (el registro es memoria) y el caso raro de
  una escritura que termina justo después de la purga — se recupera en la
  siguiente transición.
- La purga **nunca lanza ni bloquea el logout** (cada borrado es best-effort) y
  no toca ficheros ajenos al namespace ni subdirectorios.
- El barrido se ejecuta en TODO transición observable por el provider (login,
  logout, expiración, cambio de usuario), no solo en el logout.
- Tests: `__tests__/attachment-cache-purge.test.tsx` (`expo-file-system`
  mockeado con directorio falso). La purga real en dispositivo sigue siendo
  `PENDING_DYNAMIC_TEST`.

### MOB-002 — backup del SO (`app.json`)

**Android**: `"android": { "allowBackup": false }`. Es clave declarativa del
config de Expo (SDK 58, `config/app → android.allowBackup`: «if this is set to
false, no backup or restore of the application will ever be performed»), y
desactiva a la vez el Auto Backup a Google Drive y el device-to-device transfer.

- Se descartó la alternativa `dataExtractionRules` / `fullBackupContent`: **no
  son claves del app config de Expo**. Exigirían un recurso XML nativo
  (`res/xml/*`), es decir, prebuild mantenido o un config plugin propio — más
  superficie y sin ganancia sobre `allowBackup: false` (AGENTS.md §9: cero deps
  nuevas).
- Contexto del baseline: el Auto Backup de Android **ya excluye siempre** el
  directorio de `getCacheDir()` (donde vive `Paths.cache`), así que los
  adjuntos nunca fueron candidatos de backup; `allowBackup: false` cierra el
  resto del data dir (SharedPreferences, `files/`, bases de datos) — defensa en
  profundidad.
- Al estar el backup desactivado, la exclusión de `SecureStore` que hace el
  config plugin de `expo-secure-store` (`configureAndroidBackup`, por defecto
  `true`) queda subordinada: no se añade el plugin a `plugins` en esta spec.

**iOS**: no se añade ninguna clave a `ios.infoPlist`, y no por olvido: **no
existe clave de Info.plist que excluya una ruta del backup de iCloud/iTunes** —
la exclusión es por fichero (`URLResourceValues.isExcludedFromBackup`, API
nativa) y no es configurable declarativamente desde `app.json`. No hace falta
para este feature: `Paths.cache` resuelve en iOS a `Library/Caches`
(`expo-modules-core`: `AppContextConfig.cacheDirectory` =
`FileManager.default.urls(for: .cachesDirectory …)`), directorio que la política
de backup de Apple **no copia** por diseño.

- **Restricción registrada**: si algún día se escribiera contenido de negocio
  fuera de `Paths.cache` (p. ej. `Paths.document`), ese fichero SÍ entraría en
  el backup de iCloud y exigiría código nativo o config plugin para excluirlo.
  La app debe seguir escribiendo adjuntos únicamente en la caché.

**`PENDING_DYNAMIC_TEST`**: el manifiesto/Info.plist *efectivo* solo puede
comprobarse en el primer build nativo (`expo prebuild` + APK/IPA). `app.json` y
`expo export` no lo materializan, así que en esta spec MOB-002 queda como
**config declarada**, nunca como manifest verificado.

## API base URL

Se resuelve por configuración (sin secretos en el bundle): `expo.extra.apiBaseUrl` o
`EXPO_PUBLIC_API_BASE_URL`. Solo `https:`; `http:` únicamente hacia loopback
(`localhost`, `127.0.0.1`, `[::1]`) y solo en desarrollo. Sin ninguna de las dos, en
desarrollo se usa `http://localhost:7001`; fuera de desarrollo se falla en cerrado.

## Fuera de alcance en 002 (llegan con sus specs — NO implementar aquí)

- **Offline-first (caché SQLite + cola outbox)** → specs futuras de ticketing.
- **Push (`expo-notifications`)** → spec de notificaciones.
- Navegación de negocio (lista/detalle de incidentes, adjuntos).

## Notas de build/entorno

- `openapi-typescript@7.x` declara peer `typescript@^5`; Expo SDK 58 fija TS 6. La
  generación es tooling de desarrollo y se resuelve con `--legacy-peer-deps`
  (documentado en el lockfile); no afecta al bundle de la app.
- Sin secretos en el bundle (MASVS): URLs de API por config; tokens solo vía
  session-store desde 002.
