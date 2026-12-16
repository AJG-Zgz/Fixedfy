# Plan 004: Identity & Tenancy — 2FA TOTP y privacidad RGPD

> Spec: `specs/004-identity-2fa-rgpd/spec.md` (estado PROPUESTA) · Cambio OpenSpec: `openspec/changes/identity-2fa-rgpd/`
> Rama prevista: `feat/specs-004-identity-2fa-rgpd` · PR ≤400 líneas por lote con `Closes specs/004`
> Depende de: 001, 002, 003 (fusionada 2026-12-11). Deuda 003 cerrada aquí: retención IP/UA (export solo propio), pendiente de ventana rotación claves JWT (plataforma, fuera).

## 1. Bounded contexts tocados

| Contexto | Impacto |
|---|---|
| `Identity & Tenancy` | **Principal**: `User` (2FA + anonimización), entidades hijas `TwoFactorChallenge`/`RecoveryCode`, `Membership.DeactivatedAt`, CQRS de 2FA/privacidad, gate extendido, migración, job de retención. |
| — (transversal) | Snapshot de membership por petición gana `TwoFactorRequired`; auditoría amplía acciones; `IQuotaGuard` **no** se toca. |

Ningún otro contexto (Ticketing/Notification/File/Reporting/Billing) se toca.

## 2. Decisiones de arquitectura

| # | Decisión | Justificación |
|---|---|---|
| D1 | Gate `TwoFactorRequired` = patrón de 003 (fallback policy + metadata por endpoint + snapshot por BD) | Aprobado por usuario. Reutiliza la infraestructura del gate `PasswordChangeRequired`; corte por BD inmediato al desactivar 2FA. Allowlist: `/me/2fa/*`, `/me/change-password`, `/me/export`, `DELETE /me`, `/auth/refresh`, `/auth/logout`. |
| D2 | Login en dos pasos con **token de challenge opaco** (hash SHA-256 en BD, 5 min, un solo propósito) y `POST /auth/2fa/verify` | Aprobado por usuario (login permitido). Evita emitir un JWT con ámbito reducido (riesgo de confusión de scopes); un desafío opaco invalidable por BD es más estricto (ASVS sesión/autenticación). |
| D3 | `DELETE /me` = **anonimización en sitio** preservando auditoría | Aprobado por usuario. Respeta FKs (`AuditLog.ActorId`, `Membership.UserId`), RGPD (los GUID y metadatos no identifican), y mantiene trazabilidad. Último admin → `422 LastActiveAdmin`. |
| D4 | Retención como **job de fondo** (hosted service, PeriodicTimer 6 h) con `Retention:DeactivatedUsers{Enabled,Days}` | Aprobado por usuario. Sin UI ni email; reutiliza la rutina de anonimización (idempotente). |
| D5 | TOTP RFC 6238 (HMAC-SHA1, 6 dígitos, 30 s, ±1) y Base32 implementados en Infrastructure; secreto cifrado **en reposo** AES-256-GCM vía puerto `ISecretProtector` (clave `Identity:TwoFactor:EncryptionKey` de env/KeyVault) | Sin dependencias nuevas de terceros (BCL `AesGcm`, `HMACSHA1`); Domain sin criptografía (VOs + puertos); cumple protección de secretos de autenticación en reposo (ASVS criptografía). Rotación de clave de cifrado: deuda de plataforma documentada. |
| D6 | Códigos de recuperación: 10 códigos `xxxxx-xxxxx` (A-Z0-9), hash HMAC-SHA256 con la clave de protección; token de challenge hash SHA-256 | Los códigos son de alta entropía aleatoria: hash rápido es adecuado y evita 10 × Argon2id por verificación; la fuerza bruta se frena con rate-limit (10/15min) y el lockout del challenge (5 fallos). |
| D7 | Precedencia de gates: `PasswordChangeRequired` primero; el gate de 2FA solo bloquea a `TenantAdmin` activo sin 2FA | Un admin invitado completa contraseña y luego 2FA; los estados no se mezclan en una sola comprobación (SRP de cada gate). |
| D8 | **Seed dev con 2FA obligatorio desactivado**: `Identity:TwoFactor:EnforceForTenantAdmin=true` por defecto; `appsettings.Development.json` lo pone `false` para que el quickstart del README siga funcionando; `DevSeedRunner` no pre-habilita 2FA | El gate es demostrable en tests (flag activo); en dev, `admin@fixedfy.test` queda operativo sin pasos manuales. Decisión documentada en README. |
| D9 | Sin dependencias nuevas de backend; web añade **`qrcode` (MIT)** para renderizar el QR del `otpauth-uri` | TOTP/Base32/AES son BCL; el QR se renderiza cliente-side (el secreto no viaja de nuevo al servidor para dibujar). `qrcode` es MIT (§9: declarada aquí, license-check CI). |
| D10 | **Design system propio en CSS**: tokens (paleta, tipografía, espaciado, sombras) + componentes base (botones, cards, inputs, modales, tablas) en `styles.css`/CSS modules; **sin dependencias de UI**; a11y §5 (labels, contraste, focus) por defecto; móvil con tema equivalente en `StyleSheet` | Aprobado por usuario (2026-12-15). El roadmap no lo escribía explícitamente (solo "slice demostrable"); decisión del usuario para las pantallas nuevas de 004. El **sistema completo se consolida en 011** (Kanban/dashboard), donde más valor aporta. Cero coste de licencias (§9). |

## 3. Agregados y modelo

- **`User`** (raíz): `TwoFactorSecret` (VO con cifra opaca), `TwoFactorEnabled`, `TwoFactorConfirmedAt`; comportamientos `BeginTwoFactorEnrollment` (rechaza si habilitado, sobrescribe pendiente), `ConfirmTwoFactor`, `DisableTwoFactor` (rechaza `TwoFactorMandatory` en admin activo), `Anonymize(clock)` (nueva: placeholder de email, hash inservible, limpia 2FA, `IsActive=false`, emite `AccountDeleted`). Eventos: `TwoFactorEnrollmentStarted`, `TwoFactorActivated`, `TwoFactorDisabled`, `RecoveryCodesRegenerated`, `RecoveryCodeUsed`, `TwoFactorChallengeFailed`, `AccountDeleted`, `RetentionAnonymized`.
- **`TwoFactorChallenge`** (hija): hash de token, `ExpiresAt` (5 min desde emisión), `FailedCount` (≥5 → inutilizable), máx. 1 activo.
- **`RecoveryCode`** (hija): hash, `UsedAt`, se sustituyen en bloque.
- **`Membership`**: + `DeactivatedAt` (fijado en `Deactivate()`; base del job de retención).
- **`DeletedEmail`/placeholder**: `deleted-{userId:N}@anonymized.invalid` (cumple el VO `Email` y el índice único global sin colisionar).
- Compatibilidad 002/003: `LoginCommand` añade la rama 2FA antes de emitir tokens; refresh/logout y el resto del contrato intactos.

## 4. Contrato API (resumen; detalle en spec §5)

- `POST /api/v1/me/2fa/setup` → 200 `{secret, otpauth-uri}` | 409 `TwoFactorAlreadyEnabled` | 429.
- `POST /api/v1/me/2fa/activate {code}` → 200 `{recovery-codes[10]}` | 400 `TwoFactorCodeInvalid` · 409 `TwoFactorNotPending` | 429.
- `POST /api/v1/me/2fa/recovery-codes/regenerate {code}` → 200 `{recovery-codes}` | 400/401 · 409 `TwoFactorNotEnabled` | 429.
- `POST /api/v1/me/2fa/disable {password, code}` → 204 | 400/401 · 409 `TwoFactorMandatory` | 429.
- `POST /api/v1/auth/2fa/verify {two-factor-token, code}` → 200 sesión completa | 400/401 `TwoFactorTokenInvalid` · 403 `TwoFactorLocked` | 429.
- `GET /api/v1/me/export` → 200 JSON adjunto (perfil, 2FA, memberships, sesiones, audit propio ≤365d) | 429 (5/h).
- `DELETE /api/v1/me {password, code?}` → 204 | 401 · 422 `LastActiveAdmin` | 429 (3/h).
- `POST /api/v1/auth/login`: rama 2FA (`two-factor-required` kebab-case) no breaking.
- Gate: `403 TwoFactorRequired` en todo endpoint protegido para admin activo sin 2FA (allowlist D1).

## 5. Autorización y tenant

- Endpoints `me/*` y `auth/2fa/*`: **self-service** sobre el `UserId` del token (nunca parámetro del cliente); autenticación + gates; sin política de permiso adicional.
- El gate consulta el snapshot por petición (BD): `TwoFactorRequired = Role.IsTenantAdmin && Status Active && OrgIsActive && !TwoFactorEnabled`; deny-by-default se mantiene (fallback policy de 003, C-01).
- Export/borrado operan sobre datos del propio actor: el test de aislamiento de esta spec es de **auto-contención** (el JSON no contiene datos de terceros) + regresión de las baterías A-no-ve-B de 003.
- Commands y Queries re-verifican estado por BD (AGENTS §13): el snapshot no se memoriza entre peticiones.

## 6. Migraciones (EF agnóstico, dual-BD)

- `AddTwoFactorAndRetention` (aditiva, una sola ola — no toca columnas existentes):
  - `Users`: `TwoFactorSecretCipher` (string?, máx ~512), `TwoFactorEnabled` (bool, default false), `TwoFactorConfirmedAt` (timestamptz?).
  - `RecoveryCodes` (PK, FK→Users, `Hash`, `UsedAt?`, `CreatedAt`, índice por UserId).
  - `TwoFactorChallenges` (PK, FK→Users, `TokenHash` unique, `ExpiresAt`, `FailedCount`, `CreatedAt`).
  - `Memberships`: `DeactivatedAt` (timestamptz?, backfill NULL) + **índice de apoyo (`Status`, `DeactivatedAt`)** para el scan del job de retención (ARCH-01/H-10) + **[SEC-01/S-04] backfill `DeactivatedAt = NOW()` para filas `Status=Deactivated`** (reloj de retención pre-004 arranca en el despliegue) con test dual-BD.
  - **[SEC-01/S-02]** `AuditLogs`: columnas nuevas nullable `IpAddress` (≤64) y `UserAgent` (≤512) para entradas nuevas (captura en `AuditingBehavior`); históricos → NULL y el export devuelve `null`.
  - Configuraciones EF de entidades hijas: carga selectiva / delete-orphan para no hidratar las colecciones de `User` (challenges + recovery codes) en cada login (riesgo ARCH-01 §4.2) + **concurrency token en `RecoveryCode`** (consumo atómico, S-05).
- **[T1, decisión del implementador]** columna aditiva adicional `Users.IsAnonymized` (bool, default false): marcador explícito para la retención (los usuarios ya inactivos se anonimizan igual); el export y el login la respetan.
- **[CI, deuda declarada en plan §9]** `coverlet.collector` (MIT, tool de test) en el csproj de tests de Domain para medir cobertura real ≥80% en CI (hoy se estimó por mapeo de ramas ~95%).
- Seed dev idempotente: sin cambios de datos (admin sin 2FA; el flag `EnforceForTenantAdmin=false` en Development evita el bloqueo, D8).
- Tests dual-BD (Testcontainers): migración, índices, filtros globales intactos, casos de uso EF.

## 7. i18n

- Backend: claves de spec §7 en `AuthTexts`/`ProblemDetailsTexts`; paridad ES/EN en CI (tests de recursos).
- Web: `twoFactor.*`, `privacy.*` en `es.json`+`en.json`; errores por código ProblemDetails.
- Mobile: `twoFactorChallenge.*` en `es.json`+`en.json`.

## 8. Estrategia de pruebas

- **Unit Domain**: invariantes de enrolamiento/challenge/códigos/`TwoFactorMandatory`/`Anonymize`; `DeactivatedAt`.
- **Unit Application**: handlers con fakes (`ISecretProtector`, `ITotpVerifier`, `IRateLimiter`, `IAuditLogger`, repos); flujo login→challenge→verify; errores US-1…US-8.
- **Integración Api (dual-BD)**: flujos completos; challenge un solo uso; gates con allowlist; export auto-contenido; anonimización transaccional (regresión del patrón H3: un `SaveChanges`).
- **Seguridad negativa**: 5 fallos de verify → `TwoFactorLocked`; token reutilizado → 401 idéntico (expirado/usado/ajeno); rate-limits; secretos fuera de logs/auditoría/diff; placeholder sin PII.
- **Web**: Vitest+RTL (setup, QR con `qrcode`, códigos una vez, challenge, gate, privacidad) ≥70%; paridad i18n; sin `any` ni `fetch` suelto.
- **Mobile**: Jest de `login-screen` → challenge → sesión; `auth-api` con `verifyTwoFactor`.

## 9. Seguridad (ASVS 5.0.0 objetivo L2; IDs exactos por contrastar en SEC-01 — no se inventan)

| Área | Control |
|---|---|
| Autenticación | Segundo factor TOTP (RFC 6238) con secreto cifrado en reposo (AES-GCM); challenge opaco de 5 min un solo propósito; códigos de recuperación de un solo uso |
| Fuerza bruta | Rate-limits por endpoint (10/15min activate/verify por usuario+IP; 5/h setup/regen/disable/export; 3/h delete); lockout del challenge a los 5 fallos; lockout/rate-limit de login (002) intactos |
| Autorización | Self-service por UserId del token; gate por BD por petición; deny-by-default (003) intacto |
| Privacidad | Export auto-contenido (solo datos del actor, ≤365d, sin secretos); anonimización transaccional irreversible; retención configurable idempotente; sin PII en logs/auditoría/diff |
| Errores | `401` idéntico para challenge expirado/usado/ajeno (sin oráculo); `409/422` para reglas de negocio; ProblemDetails ES/EN |
| Auditoría | Acciones nuevas (`TwoFactor*`, `RecoveryCode*`, `AccountExported`, `AccountDeleted`, `RetentionAnonymized`) sin secretos ni PII en diff |

## 10. Riesgos y mitigaciones

| Riesgo | Mitigación |
|---|---|
| Secretos TOTP/URI filtrados por logs o auditoría | El diff de auditoría lleva solo metadatos; tests afirman ausencia de `secret`/`otpauth` en logs y audit; el secreto se muestra una vez al cliente y no vuelve al servidor |
| Usuario admin bloqueado fuera del gate (quickstart roto en dev) | D8: flag `EnforceForTenantAdmin` con default true y `false` en Development; README documentado |
| Brute force de códigos TOTP/recovery | Rate-limit + lockout de challenge + códigos de alta entropía con hash rápido |
| Doble gate confuso (password + 2FA) | Precedencia D7; UX web muestra cada paso en secuencia; tests del orden |
| Anonimización parcial ante fallo (usuario sin credencial pero con PII) | Una única transacción (patrón H3 de 003: un `SaveChanges`); test de rollback con fallo forzado |
| Job de retención borra por error usuarios activos | Criterio estricto: única membership `Deactivated` ≥ Days **y** usuario inactivo; idempotente; `Enabled` apagable; tests unitarios del criterio |
| Verificación TOTP dependiente de reloj | `IDateTimeProvider` (inyectable/testeable, AGENTS §4); ventana ±1 tolerante a drift |
| Clave de cifrado ausente en un entorno | Arranque falla con error explícito (validación de configuración al inicio), nunca cifrar con clave por defecto |
| Móvil sin pantalla de gestión 2FA | D2 aprobado: solo challenge; el login móvil sigue siendo usable (código se introduce ahí) |
| Conflicto de ficheros compartidos entre BE-02/BE-03/BE-04 (`AuthTokens`, `AuthErrors`, `StatusCodeFor`, snapshot, `EfAuditLogger`, `EfRefreshTokenStore`) | Secuenciación estricta BE-01→DB-01→BE-02→BE-03→BE-04; sin paralelizar tareas que tocan los mismos ficheros (ARCH-01 §4.5, H-16) |
| Medición de cobertura real ≥80% (Domain/Application) | Deuda de CI declarada en plan §9: `coverlet.collector` (MIT) pendiente de añadir a los csproj de tests (flaggada por BE-01/T1); no bloquea el lote actual |

## 10-bis. Ajustes de ARCH-01 (2026-12-12) — veredicto APROBADO CON CAMBIOS

Incorporados (registro completo con H-01…H-18 en `openspec/changes/identity-2fa-rgpd/design.md`):

- **H-01/H-02/H-18 (D5/D6)**: HKDF con subclaves separadas; `AesGcm(key, 16)` + nonce 12 bytes; recovery codes ≥50 bits con `FixedTimeEquals`.
- **H-03 (D7)**: prioridad `TwoFactorRequired` en el handler; metadata separada; matriz de exenciones con `/me/export` y `DELETE /me` **sin** exención de password-gate.
- **H-04 (snapshot)**: proyección en ambos sitios (`EfMembershipPermissionsResolver` + `DefaultMembershipResolver`); flag vía `IOptions<TwoFactorOptions>` en Application.
- **H-05 (login)**: resultado extendido (`TwoFactorRequired/Token/ChallengeExpiresIn`); auditoría `TwoFactorChallengeIssued` (nunca `LoginFailed`); regresión S02/CO-011 declarada.
- **H-06 (verify)**: `FailedCount` atómico; rate-limit de challenge inválido por IP+hash del token.
- **H-07/H-08/H-09 (D3)**: anonimización cruza 2 raíces (excepción H3); `DELETE /me` desactiva **todas** las memberships; retención exige todas ≥ Days; `Anonymize(placeholder)` parametrizado; `DeactivatedAt` vía raíz.
- **H-10 (job)**: runner en Infrastructure + adaptador `IHostedService` en Api; `IgnoreQueryFilters` solo en la query de Memberships con entrada FQN en la allowlist del escáner + test guardián (H1); índice (`Status`,`DeactivatedAt`).
- **H-11 (D8)**: el flag solo afecta al cálculo del snapshot, no a `TwoFactorMandatory`.
- **H-12 (Api)**: `verify` con `AllowAnonymous()` explícito; `TwoFactorGateRequirement` en ambas políticas; 409/422 vía `TenancyProblemWriter`; kebab-case confirmado en `JsonSetup`.
- **H-16 (export)**: puertos de lectura nuevos (`IAuditLogReader`, metadatos de refresh tokens) — scope ampliado en BE-02/BE-03, ficheros compartidos secuenciados.
- **H-17**: `422 LastActiveAdmin` alcanzable por HTTP por primera vez; consulta del invariante cubre todas las orgs del usuario.
- **H-13**: prerequisito de WEB-01/MOB-01: confirmar el patrón real de gate/login en web y móvil antes de construir el espejo.

## 10-ter. Ajustes de SEC-01 — Security Design Gate (2026-12-12): GATE SUPERADO CON CAMBIOS

Incorporados (registro completo S-01…S-13 en `openspec/changes/identity-2fa-rgpd/design.md`):

- **S-01 (obligatorio)**: deadlock resuelto — `/me/change-password` exenta de **ambos** gates (cambiar contraseña precede al enrolamiento); test del flujo completo exigido (T5/T6).
- **S-02 (obligatorio)**: `AuditLogs` gana columnas nullable `IpAddress`/`UserAgent` (captura en entradas nuevas; export devuelve `null` para históricos); scope ampliado en T2/T3.
- **S-03 (obligatorio)**: re-validación del candidato del job **dentro de la transacción** (reactivación entre selección y commit descarta al candidato); test job-vs-reactivación (T3/T6).
- **S-04 (obligatorio, confirmado por el usuario 2026-12-12)**: backfill conservador `DeactivatedAt = NOW()` para desactivados pre-004 (test dual-BD en T2).
- **S-05 (obligatorio)**: consumo atómico de recovery code (`UsedAt IS NULL` condicional / concurrency token); test doble-verify → 1 sesión (T1/T3/T6).
- **S-06/S-07/S-13**: `FixedTimeEquals` también en TOTP; challenge ≥128 bits (32 bytes base64url); HKDF completo (Extract+Expand, salt, info=etiqueta) con KAT (T3/T4).
- **S-08**: techo grueso por IP (~100/min) sobre `verify` anti-fragmentación de partición; multi-instancia sigue `PENDING_DYNAMIC_TEST`.
- **S-09/S-10/S-11/S-12**: justificación GET-export documentada; decisión explícita de NO rechazar reuso de TOTP en ventana (L2 aceptable); re-validación de `TwoFactorEnabled` en verify; test de scan de diffs históricos sin email (T6).
- **Prerrequisito de AUD-01**: ✅ **CERRADO** — contraste de IDs ASVS 5.0.0/MASWE completado vía gate de CI (tarea `CI-01`/T14, completada 2026-12-14): fuentes vendidas en `scripts/data/` con hash/tag registrados, mapping `CONFIRMADO`, test negativo demostrado; el CSV oficial es el árbitro. Queda `NOT_VERIFIED_IN_REMOTE_CI` (ejecución en GitHub Actions real cuando exista remoto) y la corrección del mapping archivado de 003 como deuda de AUD-01.
