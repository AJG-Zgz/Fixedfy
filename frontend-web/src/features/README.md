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
    En 004 (WEB-01) `login` devuelve el resultado discriminado `LoginResult`
    (`session | two-factor-challenge`, por presencia de `two-factor-token` —
    un proxy sin el campo aditivo cae siempre en sesión) y se añade
    `verifyTwoFactor` (`POST auth/2fa/verify`, misma forma `AuthTokens`).
  - `api/session-client.ts`: ÚNICA instancia del cliente con `createSessionFetch`
    compartida por auth y usuarios (varias instancias duplicarían el
    single-flight y provocarían refreshes concurrentes de la cookie rotativa).
  - `api/auth-middleware.ts`: Bearer en memoria, un único refresh ante 401 de
    ruta protegida y reintento; login/refresh/logout quedan excluidos
    (anti-bucle). Detección transversal del gate (H6): un `403` con código
    `PasswordChangeRequired` en cualquier petición protegida (incluido el
    reintento) notifica al store; rutas exentas de detección, como en el
    backend: `auth/refresh`, `auth/logout` y `me/change-password`. En 004
    (WEB-01): `auth/2fa/verify` entra TAMBIÉN en la lista anti-bucle (es
    pre-sesión: su 401 uniforme `TwoFactorTokenInvalid` no debe disparar
    refresh ni expiración) y la detección de 403 se bifurca en dos matrices de
    exención — `PasswordChangeRequired` como en 003, y `TwoFactorRequired`
    además exenta `me/2fa/*`, `me/export` y `DELETE me` (matriz S-01: estas
    tres solo saltean el gate 2FA; con contraseña pendiente siguen notificando
    `PasswordChangeRequired`, verificado por test).
  - `api/change-password-errors.ts`: códigos estables de `me/change-password`
    (`InvalidCredentials`, `WeakPassword`, `RateLimitExceeded`…) → claves
    `changePassword.errors.*`.
  - `auth-store.ts`: Zustand con `accessToken` y `passwordChangeRequired` SOLO
    en memoria; estados `anonymous | authenticating | authenticated`. El flag lo
    fijan login/refresh y `markPasswordChangeRequired` (middleware) y lo libera
    `completePasswordChange` tras el 204; logout/expiración lo reinician. Desde
    004 añade `twoFactorChallenge` (token opaco del login en dos pasos, solo en
    memoria durante el flujo), `twoFactorRequired` (gate US-3) y
    `twoFactorEnabled` (último estado OBSERVADO, no autoridad); las tres se
    reinician con la sesión.
  - `session-events.ts`: registro de listeners de expiración de sesión y de
    gate requerido (el middleware no conoce el router; navega `AuthProvider`).
    WEB-01 añade `subscribe/notifyTwoFactorRequired` (→ `/settings/security`).
  - `AuthProvider.tsx`: refresh silencioso de arranque (un intento), redirect a
    `/login` cuando la sesión expira, a `/change-password` cuando el middleware
    notifica el gate de contraseña y a `/settings/security` cuando notifica el
    de 2FA.
  - `PasswordChangeGate.tsx`: guard de ruta (US-6/H6) — con sesión autenticada y
    cambio pendiente, CUALQUIER ruta del shell redirige a `/change-password`
    (navegación bloqueada hasta completar). Es UX: la autoridad es el backend,
    que deniega cada endpoint no exento con `403 PasswordChangeRequired`. El
    gate de 2FA (`TwoFactorGate.tsx`, documentado en `two-factor/` más abajo) se
    anida DENTRO de este, replicando la precedencia del backend password > 2FA
    (S-01, sin deadlock: `me/change-password` está exento de ambos).
  - `components/LoginForm.tsx` y `pages/LoginPage.tsx`: RHF + zod, errores
    ProblemDetails traducidos y a11y (labels, `aria-invalid`, foco en el error).
    Con `passwordChangeRequired`, el login navega al gate en lugar de la app;
    con desafío de segundo factor pendiente (`two-factor-challenge`), navega a
    `/login/2fa` (004 US-2).
  - `components/ChangePasswordForm.tsx` y `pages/ChangePasswordPage.tsx`
    (ruta `/change-password`, fuera del gate): flujo US-6 con espejo LOCAL de la
    política del VO `Password` (`src/lib/password-policy.ts`; UX, no autoridad —
    el backend rechaza igualmente con `400 WeakPassword`), `429` con
    `Retry-After` traducido y 204 ⇒ gate liberado + acceso.
  - `two-factor/` — 2FA TOTP: enrolamiento, códigos de recuperación,
    desactivación y challenge de login (spec 004 US-1…US-5, WEB-01/T7; bounded
    context Identity & Tenancy). Decisiones transversales: el `two-factor-token`
    de un login en dos pasos, el `secret`/`otpauth-uri` de setup y los
    `recovery-codes` viven SOLO en memoria del store/árbol de componentes
    (nunca Web Storage ni caché de React Query; el contrato los entrega UNA vez
    y el servidor solo persiste cifra/hash — H-14); `auth/2fa/verify` queda
    fuera del ciclo 401→refresh (pre-sesión, ver `auth-middleware` arriba); sin
    endpoint de lectura del estado 2FA en el MVP, la UI usa el último estado
    observado + el sondeo `setup → 409 TwoFactorAlreadyEnabled` para alinearse
    (la autoridad es la BD por petición, el badge es informativo).
    - `api/two-factor-api.ts`: `setup` (`POST me/2fa/setup` → `{secret,
      otpauthUri}`), `activate` (`me/2fa/activate {code}` → 10 códigos),
      `regenerateRecoveryCodes` (`me/2fa/recovery-codes/regenerate`) y `disable`
      (`me/2fa/disable {password, code}` → 204), tipados sobre el cliente
      generado (sin `fetch` suelto); el `UserId` sale solo del access token
      (self-service estricto, ningún id en el cuerpo). Errores → `AuthApiError`.
      El 200 de `activate` llama `completeTwoFactorSetup` (libera el gate).
    - `api/two-factor-errors.ts`: `TWO_FACTOR_ERROR_CODES`
      (`TwoFactorCodeInvalid/TokenInvalid/Locked/AlreadyEnabled/NotPending/
      NotEnabled/Mandatory`, reusando `InvalidCredentials`/`NoActiveMembership`/
      `ValidationFailed`/`RateLimitExceeded` + `NetworkError`/`Unknown`) → claves
      `twoFactor.errors.*` (paridad ES/EN verificada en `i18n-parity.test`).
    - `lib/qr.ts`: render del QR cliente-side con `qrcode` (MIT, D9) sobre el
      `otpauth-uri`, en import dinámico (code-split: la librería no engorda el
      arranque) y salida solo como data-URL en memoria.
    - `lib/clipboard.ts`: `copyTextToClipboard` defensivo — `lib.dom` declara
      `navigator.clipboard` siempre presente pero no lo está en navegadores
      antiguos/headless; solo ESCRITURA (bajo petición explícita del usuario),
      nunca lectura, y degrada a `false` (fallback manual en la UI) sin lanzar.
    - `lib/code-validation.ts`: zod LOCAL (UX, no autoridad) del TOTP de 6
      dígitos y del código de recuperación `xxxxx-xxxxx`; el backend revalida
      igualmente (`400 TwoFactorCodeInvalid`).
    - `components/`: `TwoFactorSetupCard` (QR + secreto copiable + form de
      activación `.input--otp`; si falla el render del QR queda la clave manual),
      `RecoveryCodesPanel` (los códigos se muestran UNA vez con checkbox
      «guardados» y cierre que los destruye del DOM — irreversible en la UI;
      advierte del bloqueo sin dispositivo ni códigos), `RegenerateCodesModal`
      (exige factor vigente) y `DisableTwoFactorModal` (caso de uso del patrón
      `.modal--danger[data-confirm-step="1|2"]` (contrato de `styles.css`/WEB-00,
      primitiva `ModalDialog` de WEB-01, reutilizada en WEB-02): paso 1 advertencia,
      paso 2 password + factor; el `409 TwoFactorMandatory` del Admin se explica
      y mantiene 2FA activada) y `FeedbackAlert` (éxito/error + `Retry-After`).
    - `pages/SecuritySettingsPage.tsx` (ruta `/settings/security`, self-service
      visible a sesión autenticada) y `pages/TwoFactorChallengePage.tsx` (ruta
      `/login/2fa`, FUERA del gate porque es pre-sesión): se monta solo con un
      desafío pendiente en memoria (si no, `/login`); el 401 uniforme muestra
      «enlace o código ya no válido → re-login», el 403 `TwoFactorLocked` ofrece
      login nuevo y el éxito abre sesión como un login normal.
    - `../TwoFactorGate.tsx` (en `features/auth/`): espejo de
      `PasswordChangeGate` (US-3) — con sesión autenticada y `twoFactorRequired`,
      CUALQUIER ruta del shell redirige a `/settings/security` (navegación
      bloqueada hasta activar). El destino queda exceptuado de su propio guard
      para no autorreferenciarse, y se anida dentro de `PasswordChangeGate` (la
      precedencia password > 2FA replica la del backend, S-01). Es UX: la
      autoridad emite el `403 TwoFactorRequired` en cada endpoint no exento.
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
  Identity & Tenancy):  - `api/privacy-api.ts`: `exportData` (`GET me/export`, `parseAs: 'blob'` — la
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

- `taxonomy/` — administración de la taxonomía del tenant (spec 005 §6, T5;
  bounded context Ticketing, primer feature web del contexto):
  - `api/taxonomy-api.ts`: `listCategories/createCategory/updateCategory` y
    `listPriorities/createPriority/updatePriority` tipados sobre el cliente
    generado del contrato de T4 (cuerpo kebab `is-active`/`sort-order`/
    `created-at`; sin `fetch` suelto). PATCH PARCIAL: `undefined` = ausente
    (no viaja); `description: ""` viaja para LIMPIAR (en el cable `null` =
    ausente, decisión T2); nunca se manda `null` de PATCH desde la UI. Errores
    ProblemDetails → `AuthApiError`. Las listas llegan ORDENADAS por el
    backend (NameKey / sort-order+nombre): la UI no reordena.
  - `api/taxonomy-errors.ts`: códigos del contrato (§5): 409
    `CategoryDuplicateName`/`PriorityDuplicateName`, 422
    `TaxonomyLimitExceeded`, 404 uniforme `CategoryNotFound`/`PriorityNotFound`,
    más `Forbidden`/`ValidationFailed`/`NoActiveMembership` de los gates de 003
    y `NetworkError`/`Unknown` → claves `taxonomy.errors.*` (ES/EN).
  - `hooks/use-taxonomy.ts`: React Query con keys `['categories', sessionId]` /
    `['priorities', sessionId]` (patrón WB-01/BK-04 de 003: el tenant NO viaja
    en la key porque lo deriva el JWT; `sessionId` identifica la sesión y
    `AuthProvider` purga el caché al cerrarla) e invalidación del prefijo tras
    crear/editar/desactivar. Semilla perezosa (US-1): el primer `list*` de un
    tenant vacío SIEMBRA los defaults en el backend; la UI no tiene flujo
    especial para tenants nuevos.
  - Gate de UI «solo TenantAdmin» (D-T5-1, pendiente de ratificación del
    orquestador): el JWT no expone rol (D5 de 003) y no hay endpoint `/me` con
    permisos en el MVP, así que la pantalla sondea `GET /users` —permiso
    `User:List`, exclusivo de TenantAdmin en el catálogo de 003—: con 200
    renderiza la administración y con 403 muestra el panel «sin permiso» SIN
    consultar la taxonomía. Es UX (como el enlace `/users` de 003); la autoridad
    es `Tenant:Configure` en cada mutación. Coste: una lectura `pageSize=1`
    cacheada 60 s bajo `['taxonomy', 'admin-probe', sessionId]`.
  - `components/`: `TaxonomyTable` (lista COMPLETA con inactivas atenuadas +
    etiqueta «Inactiva» — la señal no viaja solo en color, WCAG 1.4.1—),
    `CategoryCreateForm`/`PriorityCreateForm` (RHF + zod espejo local de los
    VOs; errores 409/422/400 traducidos), `CategoryEditModal`/
    `PriorityEditModal` (edición parcial: solo viajan los campos modificados),
    `ToggleActiveModal` (confirmación accesible de desactivar/reactivar sobre
    la primitiva `ModalDialog` de 004: foco atrapado, `Escape`, devolución del
    foco; variante `danger` solo para desactivar) y pestañas
    `tablist/tab/tabpanel` con `aria-selected` y flechas ←/→.
  - `pages/TaxonomySettingsPage.tsx` (ruta `/settings/taxonomy`, dentro de
    `PasswordChangeGate → TwoFactorGate → AppLayout`; entrada «Taxonomía» en
    `nav.taxonomy`): feedback de mutaciones con `role=status/alert` y foco,
    reintentos ante error de red y estados vacíos traducidos.

El shell de la spec 001 sigue en `src/app/`, `src/components/` y `src/pages/`.
