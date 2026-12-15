# src/features/

Carpetas por bounded context (AGENTS.md §5). Cada contexto tiene su carpeta
`features/<context>/` con `components/`, `pages/`, `api/`, `hooks/` y estado, y
consume **exclusivamente** `src/api-client` (nunca `fetch` suelto).

## Implementado

- `auth/` — identity-auth (spec 002, tareas 5.1–5.5) + gate de cambio de
  contraseña obligatorio (spec 003, T7):
  - `api/auth-api.ts`: `login`, `refresh`, `logout` y `changeOwnPassword`
    (`POST me/change-password`, 204) tipados sobre el cliente generado, con
    `credentials: 'include'` para la cookie httpOnly. Login/refresh exponen
    `passwordChangeRequired` (kebab `password-change-required`, aditivo de 003).
  - `api/session-client.ts`: ÚNICA instancia del cliente con `createSessionFetch`
    compartida por auth y usuarios (varias instancias duplicarían el
    single-flight y provocarían refreshes concurrentes de la cookie rotativa).
  - `api/auth-middleware.ts`: Bearer en memoria, un único refresh ante 401 de
    ruta protegida y reintento; login/refresh/logout quedan excluidos
    (anti-bucle). Detección transversal del gate (H6): un `403` con código
    `PasswordChangeRequired` en cualquier petición protegida (incluido el
    reintento) notifica al store; rutas exentas de detección, como en el
    backend: `auth/refresh`, `auth/logout` y `me/change-password`.
  - `api/change-password-errors.ts`: códigos estables de `me/change-password`
    (`InvalidCredentials`, `WeakPassword`, `RateLimitExceeded`…) → claves
    `changePassword.errors.*`.
  - `auth-store.ts`: Zustand con `accessToken` y `passwordChangeRequired` SOLO
    en memoria; estados `anonymous | authenticating | authenticated`. El flag lo
    fijan login/refresh y `markPasswordChangeRequired` (middleware) y lo libera
    `completePasswordChange` tras el 204; logout/expiración lo reinician.
  - `session-events.ts`: registro de listeners de expiración de sesión y de
    gate requerido (el middleware no conoce el router; navega `AuthProvider`).
  - `AuthProvider.tsx`: refresh silencioso de arranque (un intento), redirect a
    `/login` cuando la sesión expira y a `/change-password` cuando el middleware
    notifica el gate.
  - `PasswordChangeGate.tsx`: guard de ruta (US-6/H6) — con sesión autenticada y
    cambio pendiente, CUALQUIER ruta del shell redirige a `/change-password`
    (navegación bloqueada hasta completar). Es UX: la autoridad es el backend,
    que deniega cada endpoint no exento con `403 PasswordChangeRequired`.
  - `components/LoginForm.tsx` y `pages/LoginPage.tsx`: RHF + zod, errores
    ProblemDetails traducidos y a11y (labels, `aria-invalid`, foco en el error).
    Con `passwordChangeRequired`, el login navega al gate en lugar de la app.
  - `components/ChangePasswordForm.tsx` y `pages/ChangePasswordPage.tsx`
    (ruta `/change-password`, fuera del gate): flujo US-6 con espejo LOCAL de la
    política del VO `Password` (`src/lib/password-policy.ts`; UX, no autoridad —
    el backend rechaza igualmente con `400 WeakPassword`), `429` con
    `Retry-After` traducido y 204 ⇒ gate liberado + acceso.
- `users/` — gestión de usuarios por el Admin (spec 003, T7; bounded context
  Identity & Tenancy):
  - `api/users-api.ts`: `listUsers` (page/pageSize/status/role; lectura de la
    cabecera `X-Total-Count`), `inviteUser` (cuerpo kebab `initial-password`) y
    `manageUser` (PATCH parcial, ≥1 campo, H11), tipados sobre el cliente
    generado; los errores del server se normalizan a `AuthApiError` (código
    estable + status + Retry-After, sin PII).
  - `api/users-errors.ts`: códigos del contrato de tenancy (`EmailNotAvailable`
    genérico F-01, `SelfManagement`, `LastActiveAdmin`, `UserNotFound`,
    `Forbidden`…) → claves `users.errors.*`.
  - `hooks/use-users.ts`: server-state con React Query, keys `['users',
    filters]`, `keepPreviousData` al paginar e invalidación del prefijo
    `['users']` tras invitar o gestionar.
  - `components/`: `InviteForm` (RHF + zod: email, rol del contrato y política
    de contraseña local; errores 400/409/403 traducidos), `UsersTable` +
    `UserRowActions` (activar; desactivar con confirmación inline por ser
    destructiva — pierde acceso inmediato; cambio de rol solo en estados
    transicionables) y `user-labels.ts` (etiquetas de rol/estado y fechas en el
    idioma activo).
  - `pages/UsersPage.tsx`: tabla paginada con techo de `pageSize` 100 (F-06),
    panel «sin permiso» ante el 403 del backend y feedback explícito de
    acciones (409 `SelfManagement`, 422 `LastActiveAdmin`, 404 `UserNotFound`).
    Sesión anónima: redirige a `/login` sin consultar el directorio.
  - Visibilidad de la entrada de navegación: los claims del JWT (`sub`,
    `tenant_id`, `tenant_slug`) no exponen rol ni permisos — D5 resuelve la
    autorización en BD por petición —, así que el enlace `/users` se muestra con
    sesión autenticada y es el backend quien deniega (`403`). La UI nunca usa el
    filtrado por render como control de autorización (baseline OWASP).

- `privacy/` — autoservicio RGPD (spec 004 US-7, WEB-02/T8; bounded context
  Identity & Tenancy):
  - `api/privacy-api.ts`: `exportData` (`GET me/export`, `parseAs: 'blob'` — la
    PII exportada NUNCA se interpreta ni persiste en el cliente, solo se
    descarga) y `deleteAccount` (`DELETE /me`, cuerpo `TwoFactorDisableRequest`;
    `code` omitido si la cuenta no usa factor). Errores ProblemDetails →
    `AuthApiError` (código + `Retry-After`) sobre el `sessionApiClient` único
    (cuyas rutas ya están exentas SOLO del gate 2FA, matriz S-01).
  - `api/privacy-errors.ts`: dos listas de códigos (`privacy.export.errors.*` /
    `privacy.delete.errors.*`) porque el mismo código significa cosas distintas
    según la acción (401: sesión inválida al exportar vs. contraseña mala al
    borrar); `LastActiveAdmin` (422) con explicación propia.
  - `lib/download.ts`: parseo defensivo de `Content-Disposition` (cabecera NO
    confiable: basename sin rutas, sin control chars, prioridad `filename*`;
    fallback `fixedfy-data.json`) y guardado del blob vía `<a download>` con
    revoke diferido.
  - `components/`: `DataExportCard` (acción + `aria-busy`) y
    `DeleteAccountModal` — caso de uso del patrón WEB-01
    `.modal--danger[data-confirm-step="1|2"]`: paso 1 advertencia de
    irreversibilidad (sin campos ni llamadas), paso 2 password obligatorio +
    código opcional. Limitación MVP documentada: el contrato no expone lectura
    del estado 2FA (visible en `/settings/security`); si hay factor activo y se
    envía vacío, el `400 TwoFactorCodeInvalid` marca el campo de código.
  - `pages/PrivacySettingsPage.tsx`: ruta `/settings/privacy` dentro de
    `PasswordChangeGate → TwoFactorGate → AppLayout`; sin lectura de estado (el
    export ES la lectura); tras el `204` cierra la sesión local con el patrón
    `auth-store.logout` (purga de caché vía `session-ended`) y navega a la
    pantalla pública.
  - `pages/AccountDeletedPage.tsx`: `/account-deleted`, ruta PÚBLICA fuera de
    los gates (como `/login`): confirmación de borrado + salida a login.

El shell de la spec 001 sigue en `src/app/`, `src/components/` y `src/pages/`.
