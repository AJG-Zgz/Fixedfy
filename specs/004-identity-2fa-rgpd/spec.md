# Spec 004: Identity & Tenancy — 2FA TOTP obligatorio para Admin y privacidad RGPD

> **Estado**: APROBADA (2026-12-12, por el usuario; decisiones D1–D4 aprobadas en la misma sesión)
> **Rama prevista**: `feat/specs-004-identity-2fa-rgpd` · PR pequeño con `Closes specs/004`
> **Referencia**: `docs/roadmap-mvp.md` Fase 1. Depende de: 001 (plataforma), 002 (identity-auth), 003 (identity-tenancy-rbac, fusionada 2026-12-11).
> **Áreas**: backend (Domain/Application/Infrastructure/Api) + frontend-web (configuración 2FA + privacidad + challenge de login) + mobile (solo challenge de login).

## 1. Contexto

- **Bounded context**: `Identity & Tenancy`.
- **Problema / motivación**: tras 003, el acceso se basa únicamente en contraseña + JWT/refresh. Un `TenantAdmin` comprometido puede administrar usuarios y datos de toda la organización. Además, el RGPD exige derechos de acceso y supresión que hoy no existen (`GET /me/export`, `DELETE /me`), y los datos de usuarios desactivados se conservan indefinidamente.
- **Decisiones aprobadas por el usuario (2026-12-12)**:
  - **D1 — Gate del admin sin 2FA**: el login de un `TenantAdmin` sin 2FA configurado **sí emite sesión**, pero todo endpoint protegido responde `403 TwoFactorRequired` hasta que la activa (patrón espejo del gate `PasswordChangeRequired` de 003: fallback policy + allowlist).
  - **D2 — Alcance móvil**: el móvil adapta **solo el challenge de login** (`two-factor-required` → pantalla de verificación TOTP). La gestión de 2FA (activar/desactivar/códigos) y RGPD (export/borrar) son web-only.
  - **D3 — `DELETE /me` = anonimización preservando auditoría**: se eliminan los datos personales (email → placeholder, hash de contraseña, secreto TOTP, códigos de recuperación), se revocan sesiones y se desactiva la membership; los `AuditLog` se conservan (el GUID del actor no es PII). Último admin activo → `422 LastActiveAdmin`.
  - **D4 — Retención configurable**: job de fondo con configuración por entorno (`Retention:DeactivatedUsers`), sin UI, sin dependencia de email (009).
- **Deuda heredada de 003** (se cierra aquí): retención de IP/UA en `AuditLog` (el export incluye solo datos del propio actor; el purge de auditoría no entra en MVP, queda registrado como deuda de plataforma junto a la rotación de claves JWT).
- **Fuera de alcance**: recuperación de 2FA por el Admin (un usuario sin dispositivo y sin códigos queda bloqueado en MVP; se documenta), SSO/OIDC, SMS, recordar dispositivo ("trust this device"), 2FA por email, borrado de AuditLog, retención configurable por tenant vía UI (015 decidirá si sube a settings), planos de billing (014).

## 2. Actores y permisos

| Actor | Alcance en esta spec |
|---|---|
| **TenantAdmin** | 2FA **obligatorio** (no puede desactivarlo); bloqueado por gate hasta activarlo; puede desactivar la cuenta propia vía `DELETE /me` (con invariante de último admin). |
| **Agent / Reporter** | 2FA **opcional** (activar/desactivar/regenerar códigos); export y borrado de cuenta propios. |
| **Job de retención** | Anonimiza (sin actor humano) usuarios cuya única membership lleva `Deactivated` ≥ N días (config). |
| **Anónimo** | Sin cambios: los endpoints de 2FA/privacidad exigen sesión. |

La autorización sigue siendo por políticas de permiso resueltas en BD (003). Los endpoints `me/*` de esta spec son **self-service**: el actor opera siempre sobre su propio `UserId` derivado del token (nunca de un id del cliente); no requieren política de permiso adicional, solo autenticación + gates.

## 3. Modelo de dominio

- **`User`** (raíz, `Fixedfy.Domain.Identity`) gana:
  - `TwoFactorSecret` (VO inmutable `TwoFactorSecret`: cifra opaca protegida en reposo — Domain solo la guarda, nunca la descifra), `TwoFactorEnabled` (bool), `TwoFactorConfirmedAt` (DateTimeOffset?).
  - Comportamientos: `BeginTwoFactorEnrollment(secretCifrada, clock)` (solo si no está habilitado; sobrescribe un enrolamiento pendiente), `ConfirmTwoFactor(clock)`, `DisableTwoFactor()` (borra secreto y códigos, invalida challenges pendientes).
  - `TwoFactorChallenge` (entidad hija): `Id`, `UserId`, `TokenHash`, `ExpiresAt` (5 min), `FailedCount`, `CreatedAt`. Máximo **un challenge activo por usuario** (uno nuevo invalida el anterior). `FailedCount >= 5` → el challenge queda inutilizable (`TwoFactorLocked`).
  - `RecoveryCode` (entidad hija): `Id`, `UserId`, `Hash` (HMAC-SHA256 con clave del servidor), `UsedAt?`, `CreatedAt`. Se emiten 10 por activación/regeneración; un solo uso.
- **`Membership`** gana `DeactivatedAt` (DateTimeOffset?, se fija en `Deactivate()`), base del job de retención.
- **Eventos de dominio**: `TwoFactorEnrollmentStarted`, `TwoFactorActivated`, `TwoFactorDisabled`, `RecoveryCodesRegenerated`, `RecoveryCodeUsed`, `TwoFactorChallengeFailed`, `AccountDeleted`, `RetentionAnonymized`.
- **Criptografía (ubicación por capas)**: RFC 6238 (TOTP, HMAC-SHA1, 6 dígitos, 30 s, ventana ±1) y Base32 (RFC 4648) se implementan en **Infrastructure**; Domain define los VOs y Application los **puertos** `ITotpVerifier`, `ISecretProtector` (AES-256-GCM, clave de `Identity:TwoFactor:EncryptionKey` en env/KeyVault). Los códigos de recuperación se guardan como HMAC-SHA256 con la misma clave de protección (los códigos son de alta entropía; se documenta la justificación). El token de challenge se guarda como hash SHA-256.
- **Prohibiciones**: Ticketing y demás contextos no conocen 2FA ni RGPD; sin `DbContext` en Api/Application; el export jamás incluye secretos (TOTP, hashes, tokens).

## 4. Historias de usuario (Given/When/Then)

### US-1: Enrolamiento de 2FA (web)

- **Given** un usuario autenticado sin 2FA activado
- **When** `POST /api/v1/me/2fa/setup`
- **Then** `200` con `{secret, otpauth-uri}` (Base32, 160 bits; URI `otpauth://totp/Fixedfy:{email}?secret=…&issuer=Fixedfy&algorithm=SHA1&digits=6&period=30`); el secreto se muestra **una vez** y se persiste cifrado con estado "pendiente" (no habilitado).
- **Given** el mismo usuario escanea el QR y confirma
- **When** `POST /api/v1/me/2fa/activate {code}` con un código TOTP válido
- **Then** `200` con `{recovery-codes: [×10]}` (se muestran **una sola vez**, se guardan solo como hash); `TwoFactorEnabled=true`.
- **Given** un código TOTP inválido o un enrolamiento no iniciado
- **When** `POST /api/v1/me/2fa/activate`
- **Then** `400 TwoFactorCodeInvalid` o `409 TwoFactorNotPending`, sin revelar el secreto; rate-limit 10/15min por usuario+IP.
- **Given** un usuario con 2FA ya activado
- **When** `POST /api/v1/me/2fa/setup`
- **Then** `409 TwoFactorAlreadyEnabled` (para re-enrolar debe desactivar primero).

### US-2: Login con 2FA (web y móvil)

- **Given** un usuario con 2FA activado y credenciales correctas
- **When** `POST /api/v1/auth/login`
- **Then** `200` con `{two-factor-required: true, two-factor-token, expires-in: 300}` y **sin** access/refresh token; el `two-factor-token` es opaco, de un solo propósito, 5 min de vida, ligado al UserId, y un login nuevo lo invalida; auditado `TwoFactorChallengeIssued` — **nunca** `LoginFailed` (ARCH-01/H-05).
- **Given** el mismo usuario con el token de challenge vigente
- **When** `POST /api/v1/auth/2fa/verify {two-factor-token, code}` con código TOTP válido (ventana ±1)
- **Then** `200` con sesión normal (`access-token`, `expires-in: 900` + cookie refresh httpOnly) — idéntico cuerpo al login sin 2FA.
- **Given** el mismo token de challenge
- **When** `verify` con código inválido (5 veces)
- **Then** las 4 primeras → `400 TwoFactorCodeInvalid` (contador por challenge, auditado `TwoFactorFailed`); la 5ª → challenge invalidado y `403 TwoFactorLocked`; además rate-limit 10/15min por usuario+IP en `verify`.
- **Given** un challenge expirado, ya usado o de otro usuario
- **When** `verify`
- **Then** `401 TwoFactorTokenInvalid` (respuesta idéntica para todos los casos; sin filtrar existencias). El rate-limit de `verify` ante challenge inválido (sin usuario identificado) se particiona por **IP + hash del token**, sin oráculo (ARCH-01/H-06).
- **Given** dos `verify` paralelos sobre el mismo challenge que fallan
- **When** ambos resuelven
- **THEN** `FailedCount` se incrementa de forma atómica (columna de versión o incremento en BD); un fallo nunca se pierde por carrera (ARCH-01/H-06).
- **Given** un usuario con 2FA activado y sin dispositivo (solo códigos de recuperación)
- **When** `verify` con un código de recuperación no usado
- **Then** sesión normal; el código queda marcado usado con **consumo atómico** (`UPDATE … WHERE UsedAt IS NULL` verificando filas afectadas o concurrency token: dos `verify` paralelos con el mismo código producen exactamente **1** sesión, SEC-01/S-05); auditado `RecoveryCodeUsed`; reusarlo → `400 TwoFactorCodeInvalid`.
- **Given** el token de challenge recibido
- **When** se inspecciona su formato
- **Then** token aleatorio de **≥128 bits** (32 bytes, base64url, `RandomNumberGenerator`), jamás derivado de datos del usuario (SEC-01/S-07).
- **Given** un usuario sin 2FA
- **When** login correcto
- **Then** `200` con `{two-factor-required: false, …}` (cuerpo previo de 002/003 intacto + flag nuevo kebab-case).

### US-3: Gate del TenantAdmin sin 2FA (obligatoriedad)

- **Given** un `TenantAdmin` activo sin 2FA configurado, con sesión emitida
- **When** llama cualquier endpoint protegido (p. ej. `GET /api/v1/users`)
- **Then** `403 TwoFactorRequired` (ProblemDetails ES/EN); los datos de otros no se exponen.
- **Given** el mismo admin
- **When** llama endpoints de la allowlist (`/me/2fa/*`, `/auth/refresh`, `/auth/logout`)
- **Then** operan con normalidad (puede activar su 2FA sin helpers). **Matriz de exenciones (ARCH-01/H-03, corregida por SEC-01/S-01)**: `/me/2fa/*` exenta solo del gate de 2FA; `/auth/refresh` y `/auth/logout` exentas de ambos gates; `/me/change-password` exenta de **ambos** gates (cambiar contraseña precede al enrolamiento; evita el deadlock del admin invitado); `/me/export` y `DELETE /me` exentas **solo** del gate de 2FA — si además tienen `PasswordChangeRequired=true` responden `403 PasswordChangeRequired` (con test).
- **Given** un admin que completa la activación
- **When** llama un endpoint protegido
- **Then** `200` (gate resuelto **por BD por petición**: desactivar 2FA vuelve a bloquear al instante, sin esperar expiración del token).
- **Given** un admin invitado con `PasswordChangeRequired=true` **y** sin 2FA
- **When** `POST /me/change-password` y luego `POST /me/2fa/setup`
- **Then** ambas responden `200` en secuencia (sin deadlock: `change-password` exenta de ambos gates, SEC-01/S-01); tras el cambio, el gate de contraseña se levanta; tras la activación, el de 2FA. Test exigido del flujo completo.
- **Given** un Agent/Reporter sin 2FA
- **When** opera normalmente
- **Then** sin bloqueo (2FA opcional para roles no admin).
- **Given** un admin con `PasswordChangeRequired=true` **y** sin 2FA
- **When** llama `POST /me/2fa/setup`
- **Then** `403 PasswordChangeRequired` (el gate de contraseña tiene precedencia; termina de cambiarla y luego activa 2FA).

### US-4: Códigos de recuperación

- **Given** un usuario con 2FA activado
- **When** `POST /api/v1/me/2fa/recovery-codes/regenerate {code}` con TOTP válido
- **Then** `200` con 10 códigos nuevos; los anteriores quedan inválidos (auditado `RecoveryCodesRegenerated`); rate-limit 5/hora por usuario.
- **Given** un TenantAdmin con 2FA activado
- **When** `POST /api/v1/me/2fa/disable {password, code}`
- **Then** `409 TwoFactorMandatory` (no puede desactivarlo; su único camino es seguir teniéndolo).

### US-5: Desactivar 2FA (Agent/Reporter)

- **Given** un Agent con 2FA activado
- **When** `POST /api/v1/me/2fa/disable {password, code}` con contraseña correcta y TOTP (o código de recuperación) válido
- **Then** `204`; secreto y códigos eliminados; challenges pendientes invalidados; auditado `TwoFactorDisabled`; rate-limit 5/hora.
- **Given** contraseña o código incorrectos
- **When** `disable`
- **Then** `401 InvalidCredentials` / `400 TwoFactorCodeInvalid` respectivamente (sin desactivar).

### US-6: Exportación de datos personales (RGPD — acceso)

- **Given** un usuario autenticado (cualquier rol)
- **When** `GET /api/v1/me/export`
- **Then** `200` con `Content-Disposition: attachment; filename=fixedfy-data-YYYYMMDD.json` y JSON legible por máquina:
  - `profile`: `{id, email, createdAt, lastLoginAt, isActive}`
  - `two-factor`: `{enabled, recoveryCodesRemaining}`
  - `memberships`: `[{organizationId, organizationName, role, status, createdAt, activatedAt, deactivatedAt}]`
  - `sessions`: metadatos de refresh tokens `{createdAt, expiresAt, revokedAt}` (sin hashes ni secretos)
  - `audit-entries`: entradas donde actor = el propio usuario, últimos 365 días `{action, entity, at, ip, user-agent}` (son sus propios datos; nunca las de otros actores)
- **Given** más de 5 exportaciones en 1 hora por el mismo usuario
- **When** otra petición
- **Then** `429` con `Retry-After`; auditado `AccountExported` (sin el contenido).
- **Given** el export de un usuario del tenant A
- **When** se inspecciona el JSON
- **Then** no contiene datos personales de otros usuarios ni datos de organizaciones ajenas (test de auto-contención).

### US-7: Supresión de la cuenta (RGPD — olvido)

- **Given** un usuario autenticado (con 2FA activado o no)
- **When** `DELETE /api/v1/me {password, code?}` con contraseña correcta (y TOTP/código de recuperación si 2FA activado)
- **Then** `204`; en una única transacción: revoca todos sus refresh tokens; `User` anonimizado en sitio (email → `deleted-{userId}@anonymized.invalid`, hash de contraseña inservible —señuelo aleatorio tipo `DummyHash`—, secreto TOTP y códigos eliminados, `IsActive=false`); **todas** sus memberships → `Deactivated` (con `DeactivatedAt`); auditado `AccountDeleted` (actor = GUID, sin PII). La anonimización cruza las raíces `User` y `Organization` en un solo commit (excepción documentada al patrón H3 de 003, ARCH-01/H-07); la mutación de membership va vía raíz `Organization` (ARCH-01/H-08).
- **Given** un usuario con **0** memberships (caso posible tras el seed de 003)
- **When** `DELETE /me`
- **Then** funciona: solo anonimiza su `User` (ARCH-01/H-07).
- **Given** un usuario con **más de una** membership (futuro multi-org)
- **When** `DELETE /me`
- **Then** todas quedan `Deactivated` (ARCH-01/H-07).
- **Given** el último `TenantAdmin` activo de su organización
- **When** `DELETE /me`
- **Then** `422 LastActiveAdmin` y nada se modifica (mismo invariante de 003).
- **Given** un usuario borrado (anonimizado)
- **When** intenta login con su email anterior (o el placeholder)
- **Then** `401 InvalidCredentials` (cuenta inactiva y sin credencial).
- **Given** el Admin de la organización lista usuarios tras un borrado
- **When** `GET /api/v1/users`
- **Then** la membership desactivada del usuario borrado aparece con email placeholder y estado `Deactivated` (sin filtrado retroactivo; sin PII).
- **Given** los AuditLog del usuario borrado
- **When** se consultan
- **Then** se conservan íntegros con el GUID del actor (la trazabilidad no es PII); sin referencias al email en claro.
- **Given** contraseña incorrecta
- **When** `DELETE /me`
- **Then** `401 InvalidCredentials`; rate-limit 3/hora por usuario.

### US-8: Retención configurable (job de fondo)

- **Given** la configuración `Retention:DeactivatedUsers {Enabled, Days}` (por defecto `Enabled=true`, `Days=90` en producción; validación: `Days >= 1`)
- **When** el job de retención (hosted service con PeriodicTimer, cada 6 h) examina usuarios **inactivos cuyas todas sus memberships están `Deactivated` desde hace ≥ `Days`** (ARCH-01/H-07)
- **Then** aplica la misma anonimización de US-7 (idéntico resultado y auditoría con acción `RetentionAnonymized`, actor de sistema); idempotente: un usuario ya anonimizado no se re-procesa; el tick sin candidatos NoOp **no audita** (solo log, ARCH-01/H-14); **re-validación dentro de la transacción** (re-lectura de `IsActive` y estado vigente de las memberships en el commit: si un admin reactivó la membership en el intervalo, el candidato se descarta — SEC-01/S-03, con test job-vs-reactivación).
- **Given** memberships desactivadas **antes** del despliegue de 004 (con `DeactivatedAt` aún NULL)
- **When** corre la migración
- **Then** backfill conservador `DeactivatedAt = NOW()` (el reloj de retención arranca en el despliegue; nunca borra antes de tiempo — SEC-01/S-04), con test dual-BD del backfill.
- **Given** `Enabled=false` (o el flag en un despliegue que lo decida así)
- **When** corre el job
- **Then** no procesa nada (NoOp observable en logs, sin errores).
- **Given** un usuario con membership desactivada hace 89 días (con `Days=90`)
- **When** corre el job
- **Then** no se anonimiza (umbral estricto `>=`).

## 5. API (resumen de contrato; detalle en escenarios)

Todos con ProblemDetails RFC7807 localizado ES/EN, kebab-case JSON, validación FluentValidation, rate-limits según cada endpoint:

| Método y ruta | Auth | Éxito | Errores |
|---|---|---|---|
| `POST /api/v1/me/2fa/setup` | sesión | `200 {secret, otpauth-uri}` | 401 · 409 `TwoFactorAlreadyEnabled` · 429 (5/h) |
| `POST /api/v1/me/2fa/activate` | sesión | `200 {recovery-codes}` | 400 `TwoFactorCodeInvalid` · 409 `TwoFactorNotPending` · 429 (10/15min) |
| `POST /api/v1/me/2fa/recovery-codes/regenerate` | sesión | `200 {recovery-codes}` | 400/401 · 409 `TwoFactorNotEnabled` · 429 (5/h) |
| `POST /api/v1/me/2fa/disable` | sesión | `204` | 400/401 · 409 `TwoFactorMandatory` · 429 (5/h) |
| `POST /api/v1/auth/2fa/verify` | token challenge | `200` sesión completa | 400/401 `TwoFactorTokenInvalid` · 403 `TwoFactorLocked` · 429 (10/15min) |
| `GET /api/v1/me/export` | sesión | `200` JSON adjunto | 401 · 429 (5/h) |
| `DELETE /api/v1/me` | sesión | `204` | 401 · 422 `LastActiveAdmin` · 429 (3/h) |

Modificaciones no breaking:
- `POST /api/v1/auth/login`: cuando `TwoFactorEnabled=true`, el cuerpo cambia a `{two-factor-required: true, two-factor-token, expires-in: 300}` (sin tokens); en caso contrario añade `two-factor-required: false` al cuerpo existente.
- Snapshot por petición de 003 (`{Role, Status, PasswordChangeRequired, OrgIsActive}`) se extiende con `TwoFactorRequired` (`TenantAdmin` activo && `!TwoFactorEnabled`) para el gate.
- Swagger actualizado con ejemplos; el `two-factor-token` y el `secret` documentados como de un solo uso/mostrar.

## 6. Reglas de dominio (síntesis)

1. Un `User` tiene como máximo un enrolamiento pendiente y un challenge de login activo; ambos se invalidan entre sí ante nueva operación.
2. `TwoFactorEnabled=true` ⇒ existen ≥1 código de recuperación vigente al momento de activar; `DisableTwoFactor` borra secreto, códigos y challenges.
3. Un `TenantAdmin` activo con organización activa no puede quedar con `TwoFactorEnabled=false` **por decisión propia** (dominio rechaza `DisableTwoFactor` con `TwoFactorMandatory`).
4. Los códigos de recuperación son de un solo uso y se sustituyen en bloque.
5. La anonimización es transaccional e irreversible; tras ella el usuario no puede autenticarse.
6. **Cuotas billing**: ninguna (nada de esta spec crea recursos facturables; `IQuotaGuard` no se toca).

## 7. i18n keys (ES/EN, paridad en CI)

- **Backend** (`AuthTexts`/`ProblemDetailsTexts`): `TwoFactorRequired`, `TwoFactorMandatory`, `TwoFactorAlreadyEnabled`, `TwoFactorNotPending`, `TwoFactorNotEnabled`, `TwoFactorTokenInvalid`, `TwoFactorCodeInvalid`, `TwoFactorLocked`, `AccountExported`, `AccountDeleted`, `RetentionAnonymized` (+ acción de auditoría `TwoFactorChallengeIssued`; reuso `LastActiveAdmin`, `InvalidCredentials`, `WeakPassword` de 002/003).
- **Web**: `twoFactor.*` (setup, activate, challenge, recovery, disable, gate), `privacy.*` (export, delete), claves de errores por código ProblemDetails.
- **Mobile**: `twoFactorChallenge.*` (título, descripción, código, verificar, error).

## 8. Tests de aceptación (mínimos)

- **Domain (unit, ≥80%)**: enrolamiento/confirmación/desactivación; un solo challenge activo; 5 fallos → `TwoFactorLocked`; consumo único de código de recuperación; invariante `TwoFactorMandatory`; `Membership.DeactivatedAt`.
- **Application (unit)**: handlers setup/activate/regenerate/disable/verify/export/delete/retención; errores US-1…US-8; validadores FluentValidation; sin DbContext en Application.
- **Integración (Api, dual-BD Postgres+SQL Server)**: flujos US-1…US-8 completos; challenge de un solo uso; gates con allowlist; rate-limits smoke; regeneración del schema de api-client sincronizada.
- **Seguridad negativa**: `verify` reutilizando token consumido → 401; fuerza bruta sobre `verify` → 429/lock; export de usuario de A no contiene datos de B; `DELETE /me` de otro id no existe (self-service estricto: no hay parámetro de usuario); secretos/PII ausentes de logs y diffs de auditoría.
- **Web (Vitest+RTL ≥70%)**: pantalla setup (QR + activar + códigos una vez), challenge de login, gate `TwoFactorRequired`, página privacidad (export descargable, borrado con confirmación), paridad i18n.
- **Mobile (Jest)**: login → challenge → sesión establecida; token challenge no persiste más allá del flujo.
