# Diseño: identity-2fa-rgpd (spec 004)

## Contexto y estado actual

003 fusionada (PR #5, `79ac750`): `User` sin `TenantId`, `Membership` como única autoridad de tenant/rol, permisos resueltos por BD (`IMembershipPermissionsResolver` con snapshot por petición `{Role, Status, PasswordChangeRequired, OrgIsActive}`), gate `PasswordChangeRequired` como fallback policy + metadata por endpoint con allowlist (`me/change-password`, `auth/refresh`, `auth/logout`), auditoría vía `AuditingBehavior`, login/refresh/logout + `me/change-password` operativos. Deudas 003 cerradas aquí: retención de datos de desactivados; IP/UA limitada al export del propio actor (purge de AuditLog queda como deuda de plataforma con la rotación de claves JWT).

## Decisiones de arquitectura

- **D1 (usuario)**: gate `TwoFactorRequired` para `TenantAdmin` activo sin 2FA — reutiliza el mecanismo de 003 (fallback policy + metadata + snapshot por BD). Login permitido; endpoints protegidos → `403 TwoFactorRequired`.
- **D2 (usuario)**: móvil solo challenge de login; gestión 2FA y RGPD web-only.
- **D3 (usuario)**: `DELETE /me` = anonimización en sitio preservando auditoría (GUID del actor no es PII; FKs intactas). **[ARCH-01/H-07]** la anonimización toca **dos raíces** (`User` + `Organization`, dueña de `Membership`): precedentes de 003 ya cruzan raíces en un commit (H3) — se documenta la excepción a «un agregado por transacción». **[ARCH-01/H-08]** `DeactivatedAt` se fija dentro de `Membership.Deactivate()` y la mutación va **vía raíz `Organization`** (hijas solo vía raíz). **[ARCH-01/H-07]** semántica fijada: `DELETE /me` desactiva **todas** las memberships del usuario (funciona con 0 memberships: solo anonimiza); la retención exige **todas** desactivadas ≥ Days (consistencia con H-07). **[ARCH-01/H-09]** `Anonymize(placeholder)` recibe el placeholder como parámetro (política fuera del Domain; el VO `Email` lo acepta — verificado: regex y ≤254 chars); el «hash inservible» es un hash señuelo aleatorio (mismo patrón que `DummyHash` en `LoginCommand`) y el bloqueo real queda en `IsActive=false` + guard de `RecordLoginSuccess`.
- **D4 (usuario)**: retención = job de fondo + `Retention:DeactivatedUsers{Enabled,Days}` (default true/90), sin UI.
- **D5**: TOTP RFC 6238 (HMAC-SHA1, 6 dígitos, 30 s, ventana ±1) y Base32 en Infrastructure; secreto cifrado en reposo AES-256-GCM vía puerto `ISecretProtector`; clave de `Identity:TwoFactor:EncryptionKey` (env/KeyVault, 32 bytes base64; arranque falla explícitamente si falta; jamás clave por defecto). **[ARCH-01/H-02]** `new AesGcm(key, 16)` con tag GCM explícito de 16 bytes (el ctor sin tag está obsoleto en .NET 8 y el build es warnings-as-errors); nonce aleatorio de 12 bytes por operación, almacenado junto a la cifra (≈ 12+16+N, encaja en la columna ~512). **[SEC-01/S-06]** la comparación del código TOTP también usa `CryptographicOperations.FixedTimeEquals` (tiempo constante; control estructural con test unitario de contrato). **[SEC-01/S-10 — decisión explícita]** NO se implementa el rechazo de reuso del mismo código TOTP dentro de la ventana (guardar último timestep); aceptado a L2 (códigos rotan cada 30 s y el rate-limit limita el reuso); documentado como riesgo residual.
- **D6**: challenge opaco (hash SHA-256 en BD, 5 min, máx. 1 activo, 5 fallos → inutilizable); recovery codes (10, un solo uso) con HMAC-SHA256 (alta entropía ⇒ hash rápido adecuado; fuerza bruta frenada por rate-limit). **[ARCH-01/H-01]** la clave de MAC se **deriva por HKDF** de la clave maestra con etiquetas separadas (`totp-encryption`, `recovery-mac`); jamás la misma clave para cifrado y MAC sin derivación. **[ARCH-01/H-18]** formato fijado: `xxxxx-xxxxx` A-Z0-9 (10 símbolos ≈ 50 bits de entropía); comparación normalizada (sin guion, minúsculas) con `CryptographicOperations.FixedTimeEquals`. **[SEC-01/S-07]** el token de challenge es aleatorio de **≥128 bits** (32 bytes, base64url, `RandomNumberGenerator`); test de formato/longitud en BE-02. **[SEC-01/S-13]** HKDF en modo completo (Extract+Expand), salt explícito (vacío) e `info` = etiqueta de subclave; KAT de vectores para ambas subclaves en BE-03. **[SEC-01/S-05]** el consumo de recovery code es **atómico** (`UPDATE … WHERE UsedAt IS NULL` verificando filas afectadas, o concurrency token en `RecoveryCode`): dos `verify` paralelos con el mismo código producen exactamente **1** sesión; test en BE-05.
- **D7**: precedencia de gates — `PasswordChangeRequired` primero; `TwoFactorRequired` solo para admin activo sin 2FA. **[ARCH-01/H-03]** la precedencia existe como prioridad de códigos en `TenancyAuthorizationHandler` (PasswordChangeRequired > NoActiveMembership > Forbidden): se inserta `TwoFactorRequired` entre ambas (ajustando `RecordFailure`). Metadata **separada** `SkipTwoFactorGateMetadata` (no reutilizar la del password-gate: los allowlists difieren). Matriz de exenciones por endpoint: `/me/2fa/*` → solo `SkipTwoFactorGate`; `/auth/refresh` y `/auth/logout` → ambas; `/me/change-password` → **ambas** (**SEC-01/S-01**: exenta solo del password-gate causaría un *deadlock* — un admin con `PasswordChangeRequired=true` y sin 2FA no podría completar ninguno de los dos pasos; cambiar contraseña precede lógicamente al enrolamiento; test exigido: ambos flags → `change-password` 200 → `setup` 200 → gate levantado); `/me/export` y `DELETE /me` → solo `SkipTwoFactorGate` (con `PasswordChangeRequired=true` responden `403 PasswordChangeRequired`, con test). Tras la corrección, única excepción legítima de doble exención: `/auth/refresh` y `/auth/logout` (y ahora `me/change-password`).
- **D8**: `Identity:TwoFactor:EnforceForTenantAdmin=true` (default); `false` en `appsettings.Development.json` para que el seed `admin@fixedfy.test` siga operativo y el quickstart no se rompa. **[ARCH-01/H-11]** el flag afecta **solo** al cálculo de `TwoFactorRequired` del snapshot (aplicado en Application vía `IOptions<TwoFactorOptions>`, con el resolver haciendo solo lookup); nunca modifica la regla de dominio `TwoFactorMandatory`.
- **D9**: sin dependencias NuGet nuevas (BCL `AesGcm`, `HMACSHA1`); web añade `qrcode` (MIT, renderizado cliente del `otpauth-uri`).
- **D10 (usuario, 2026-12-15)**: **design system propio en CSS** — tokens (paleta/tipografía/espaciado/sombras) + componentes base (botón, input, card, modal, tabla) sin dependencias de UI, con a11y §5 por defecto; tema equivalente en móvil vía `StyleSheet`. El sistema completo se **consolida en 011** (Kanban/dashboard). Origen: el roadmap solo implica "slice demostrable"; el usuario pide diseño atractivo para las pantallas nuevas.

## Componentes y límites

- **Domain.Identity** (`backend/src/Fixedfy.Domain.Identity/`): estado y comportamientos de `User` (enrolamiento/confirmación/desactivación/anonimización), hijas `TwoFactorChallenge` y `RecoveryCode`, VO `TwoFactorSecret` (cifra opaca), `Membership.DeactivatedAt`, eventos (`TwoFactorEnrollmentStarted`, `TwoFactorActivated`, `TwoFactorDisabled`, `RecoveryCodesRegenerated`, `RecoveryCodeUsed`, `TwoFactorChallengeFailed`, `AccountDeleted`, `RetentionAnonymized`). Domain sin criptografía: guarda cifras y compara hashes delegados.
- **Application.Identity** (`Ports/`, `Commands/`): `ISecretProtector`, `ITotpVerifier` (+ emisión de secreto Base32 y URI otpauth como lógica de Application sobre el puerto); comandos `BeginTwoFactorSetup`, `ActivateTwoFactor`, `RegenerateRecoveryCodes`, `DisableTwoFactor`, `VerifyTwoFactor`, `ExportMyData`, `DeleteMyAccount`, `RetentionAnonymizationTick` (caso de uso del job); modificación de `LoginCommand` (rama 2FA antes de emitir tokens); snapshot extendido con `TwoFactorRequired`; validadores FluentValidation; acciones de auditoría. **[ARCH-01/H-16]** el export necesita **puertos de lectura nuevos** (`IAuditLogReader`: entradas por actor ≤365 días con IP/UA; metadatos de refresh tokens por usuario en `IRefreshTokenStore` — sin hashes ni secretos): amplía el scope de BE-02/BE-03 sobre ficheros compartidos (`EfAuditLogger`, `EfRefreshTokenStore`) — secuenciación estricta BE-02→BE-03. **[ARCH-01/H-14]** el tick NoOp del job no audita (solo log); cada usuario anonimizado se audita con un comando de sistema (actor sistema, tenant null, acción `RetentionAnonymized`, diff sin email/PII).
- **Infrastructure** (Criptografía, Repos, Migraciones, Job): `AesGcmSecretProtector`, `Rfc6238TotpVerifier` (vectores del RFC en tests), `Base32`, hash HMAC-SHA256 de recovery codes, repos EF, migración `AddTwoFactorAndRetention`. **[ARCH-01/H-10]** el job de retención sigue el patrón del seed: **runner en Infrastructure sin referencia a Hosting.Abstractions + adaptador `IHostedService` en Api**; se registra **siempre** (a diferencia del seed), con `Enabled=false` → NoOp logueado; la query de `Memberships` necesita `IgnoreQueryFilters` + **nueva entrada por FQN en la allowlist del escáner** con comentario justificativo y test que falla si la entrada se pierde (patrón H1 de 003; solo esa query la necesita — `Users`, `RefreshTokens`, `AuditLogs`, `TwoFactor*` no llevan filtro). **[SEC-01/S-03]** el caso de uso del tick **re-valida dentro de la transacción** antes de anonimizar: re-lee `IsActive` y el estado vigente de todas las memberships en el commit (UPDATE condicional verificando filas afectadas o concurrency token) — si un admin reactivó la membership en el intervalo, el candidato se descarta; test job-vs-reactivación en BE-05.
- **Api** (`Endpoints/`, `Setup/Authorization`, `Resources`, `Contracts`): endpoints finos, gate extendido, ProblemDetails ES/EN, Swagger con ejemplos.
- **Web** (`features/auth/two-factor`, `features/privacy`, `auth-middleware`, gate) y **Mobile** (`login-screen`, `two-factor-challenge-screen`, `auth-api`).

Límites de confianza: el `two-factor-token` y el `code` llegan del cliente (no confiables); toda decisión de sesión/gate se resuelve por BD. El `UserId` del actor SIEMPRE del token, jamás del cuerpo.

## Contratos / API / eventos

Ver spec §5 (tabla completa). Mutaciones no breaking en login (`two-factor-required` kebab-case). Eventos de integración: ninguno externo (los eventos de dominio se consumen internamente; Notification llega en 009).

## Modelo de datos y persistencia

Migración aditiva única (`AddTwoFactorAndRetention`, EF agnóstico, dual-BD):
- `Users`: `TwoFactorSecretCipher` (string?, ~512), `TwoFactorEnabled` (bool false), `TwoFactorConfirmedAt` (timestamptz?).
- `RecoveryCodes`: PK, FK→Users, `Hash`, `UsedAt?`, `CreatedAt` (índice UserId).
- `TwoFactorChallenges`: PK, FK→Users, `TokenHash` (unique), `ExpiresAt`, `FailedCount`, `CreatedAt`.
- `Memberships`: `DeactivatedAt` (timestamptz?) + **índice de apoyo (`Status`, `DeactivatedAt`)**.
- **[SEC-01/S-02]** `AuditLogs`: columnas nuevas **nullable** `IpAddress` (string?, máx. 64) y `UserAgent` (string?, máx. 512) para las entradas nuevas (captura en `AuditingBehavior`/contexto de auditoría); los históricos quedan NULL y el export devuelve `ip/user-agent: null` en ellas. Añadidas a DB-01 (mismo lote aditivo; amplía el scope de H-16).
- **[SEC-01/S-04]** Backfill de `DeactivatedAt = NOW()` (fecha del despliegue) para filas con `Status=Deactivated`: opción conservadora adoptada — el reloj de retención de los usuarios desactivados **antes** de 004 arranca en el despliegue, nunca borra antes de tiempo. Test dual-BD del backfill.
- Seed dev sin cambios de datos. Sin `EnsureCreated`; gate de deriva de migraciones de CI.

## Flujo de autenticación y autorización

1. Login: credenciales (002) → si `TwoFactorEnabled`: se emite challenge (hash persistido, 5 min) y respuesta `{two-factor-required: true, two-factor-token}` **sin tokens**; si no: respuesta de 002/003 + `two-factor-required: false`. **[ARCH-01/H-05]** el resultado de `LoginCommand` se extiende (`AuthTokens` + `TwoFactorRequired`/`TwoFactorToken`/`ChallengeExpiresIn`, o resultado discriminado `LoginOutcome`): `AuditingBehavior` audita el login con challenge pendiente con acción nueva `TwoFactorChallengeIssued` — **nunca** `LoginFailed` — actualizando su case y tests S02/CO-011; regresión declarada en los tests de 002/003 que asertan el cuerpo `AuthResponse` y la acción `LoginSuccess`.
2. Verify: valida challenge (activo, no expirado, fallos <5) → `ITotpVerifier` (±1) o recovery code no usado → sesión normal de 002 (access 15m + cookie refresh rotativo) + auditoría. Fallo: `FailedCount++` (evento `TwoFactorChallengeFailed`); 5º fallo → challenge inutilizable (`403 TwoFactorLocked`). **[ARCH-01/H-06]** el incremento de `FailedCount` ante verify paralelos usa incremento atómico o columna de versión (no read-modify-write a ciegas); el rate-limit de `verify` ante challenge inválido (sin UserId conocido) se particiona por **IP + hash del token**, sin oráculo. **[SEC-01/S-08]** además se aplica un **techo grueso solo por IP** (~100/min) sobre `verify`, porque la partición IP+hash se fragmenta con tokens aleatorios y nunca acumularía (bounding de DoS); bucket "unknown" tras proxy sigue en deuda 003 (`PENDING_DYNAMIC_TEST`). **[SEC-01/S-05]** el consumo del recovery code es atómico (D6). **[SEC-01/S-11]** el handler re-valida por BD que el usuario sigue con `TwoFactorEnabled` y que el challenge pertenece al enrolamiento activo (2FA desactivada o enrolamiento sobrescrito entre login y verify → `401 TwoFactorTokenInvalid`); test negativo en BE-05.
3. Gate (por petición, BD): snapshot extendido `{..., TwoFactorRequired}`; fallback policy de 003 evalúa `PasswordChangeRequired` → `TwoFactorRequired` → `NoActiveMembership` → permisos; **[ARCH-01/H-04]** `TwoFactorRequired` se proyecta en **ambos** sitios que proyectan el snapshot (`EfMembershipPermissionsResolver` y `DefaultMembershipResolver`, ruta H1), calculado en Application vía `IOptions<TwoFactorOptions>` (flag D8); test de que con flag=false el campo es siempre false. Allowlist según matriz D7. Deny-by-default intacto (C-01 de 003).
4. Autorización de `me/*`: self-service estricto (UserId del token); sin parámetros de usuario en el cuerpo. **[ARCH-01/H-12]** `POST /auth/2fa/verify` declara `AllowAnonymous()` **explícito** (patrón C-01 de `AuthEndpoints`); `TwoFactorGateRequirement` se añade a **ambas** políticas (`AuthenticatedPolicy` y las de permiso en `AuthorizationSetup`) para que también `/users` etc. bloqueen al admin sin 2FA; los `409`/`422` de 2FA se enrutan por `TenancyProblemWriter` (soporta más códigos y `Retry-After`). Naming JSON kebab-case confirmado (`JsonSetup.KebabCaseLower`).

## Contexto y aislamiento multi-tenant

Los datos de 2FA/privacidad pertenecen al `User` (global, sin tenant): el acceso es exclusivamente self-service por token, por lo que no hay superficie cross-tenant nueva. Pruebas: export auto-contenido (sin datos de terceros ni de organizaciones ajenas); regresión de las baterías A-no-ve-B de 003; `GET /users` sin filtrado retroactivo (el borrado deja membership `Deactivated` con placeholder). El job de retención opera por `UserId` global con exención por FQN en la allowlist del escáner `IgnoreQueryFilters` (patrón H1 de 003) y nunca recibe tenant del exterior.

## Threat model

| Activo | Actor | Trust boundary | Amenaza | Impacto | Mitigación | Evidencia/prueba |
|---|---|---|---|---|---|---|
| Cuenta TenantAdmin | Atacante externo | Internet → API | Password spraying + ausencia de 2º factor | Compromiso total de la org | 2FA obligatorio + gate por BD | T6: gate sin 2FA → 403 |
| Códigos TOTP/recovery | Atacante con credencial | Internet → API | Fuerza bruta de 6 dígitos | Bypass del 2º factor | Rate-limit 10/15min/user+IP, lock de challenge a 5 fallos, ventana ±1 | T6: batería de verify |
| Secreto TOTP | Atacante con acceso a BD | BD → API | Lectura del secreto | Generación de códigos | AES-256-GCM en reposo, clave externa; ausente de logs/auditoría | T4: tests protector; T6: grep de logs |
| Challenge token | Atajos de sesión | Cliente → API | Reuso/expiración/adivinación | Sesión sin 2º factor | Hash SHA-256, 5 min, un solo uso, máx. 1 activo; `401` idéntico en todos los casos inválidos (sin oráculo) | T6 |
| Export RGPD | Usuario malicioso | API → navegador | Exfiltración masiva | Fuga de datos | Auto-contenido (solo actor), sin secretos, rate-limit 5/h, auditado | T6: auto-contención |
| DELETE /me | Administrador único | API → BD | Cierre de cuenta que deja la org sin admin | Denegación de administración | Invariante último admin → `422` antes de anonimizar | T6 |
| Job de retención | — (sistema) | Hosted service → BD | Borrado en exceso | Pérdida de datos | Criterio estricto (todas sus memberships `Deactivated` ≥ Days + usuario inactivo), idempotente, flag `Enabled`, tests del criterio | T6 |
| Email placeholder | — | BD/UI | Re-identificación | RGPD | Placeholder irreversible `deleted-{guid}@anonymized.invalid` (aceptado por el VO `Email`, único por construcción) | T6 |
| Challenge FailedCount | Script concurrente | API → BD | Verify paralelos manipulan contador | Bypass del lock de 5 fallos | Incremento atómico / columna de versión; rate-limit de verify particionado por IP+hash del token cuando el challenge es inválido + techo grueso por IP (~100/min, S-08) | T6: test de concurrencia |
| Recovery code | Usuario / segundo dispositivo | API → BD | Doble verify paralelo con el mismo código de un solo uso | 2 sesiones con un solo código (violación regla dominio 4) | Consumo atómico: `UPDATE … WHERE UsedAt IS NULL` verificando filas afectadas o concurrency token | BE-05: doble verify → exactamente 1 sesión (S-05) |
| Enrolamiento 2FA (secreto/códigos) | Phishing / screen-scraping | Web → navegador | Captura del QR/secreto o de los recovery codes mostrados una sola vez | Generación de códigos por el atacante | HTTPS; secreto y códigos jamás en logs/auditoría ni re-servidos por la API (emisión única); QR solo en memoria del cliente | T6: grep de logs y respuestas |
| Job de retención | Admin reactivador (carrera) | Job ↔ Api concurrentes | Reactivación de membership entre selección del candidato y commit del job | Anonimización de un usuario activo (pérdida de cuenta, irreversible) | Re-validación dentro de la transacción (re-lectura de IsActive/estado, UPDATE condicional verificando filas afectadas) | BE-05: test job-vs-reactivación (S-03) |
| Auditoría (IP/UA) | Procesado RGPD | BD → export | IP/UA residuales tras anonimización | Re-identificación potencial | Captura solo en entradas nuevas (columnas nullable, S-02); export solo datos propios; base de interés legítimo/deber legal a documentar en registro de tratamientos (acción legal externa); purge = deuda plataforma | BE-05: scan de diffs históricos sin email en claro (S-12) |

## Privacidad y tratamiento de datos

- Minimización: el export incluye solo datos del actor (perfil, membresías, metadatos de sesión, audit propio ≤365 días con IP/UA — datos del propio sujeto); jamás secretos ni hashes.
- Supresión: anonimización transaccional e irreversible (patrón H3: un `SaveChanges`), conservando auditoría (GUID sin PII).
- Conservación: `Retention:DeactivatedUsers{Enabled,Days}` (default 90) — cierra la deuda 003 de retención; purge de AuditLog y rotación de claves quedan como deuda de plataforma documentada.
- Sin PII en logs (Serilog) ni en diffs de auditoría; el placeholder no es PII.

## Logging, auditoría y errores

- Auditoría (`AuditingBehavior` de 003) con acciones nuevas: `TwoFactorSetup`, `TwoFactorActivated`, `TwoFactorDisabled`, `TwoFactorLoginSuccess`, `TwoFactorChallengeIssued` (login con challenge pendiente — nunca `LoginFailed`), `TwoFactorFailed`, `RecoveryCodesRegenerated`, `RecoveryCodeUsed`, `AccountExported`, `AccountDeleted`, `RetentionAnonymized` — diff solo metadatos (sin secretos, códigos, PII). **[SEC-01/S-02]** las entradas nuevas capturan IP/UA en las columnas nullable nuevas de `AuditLogs` (los históricos quedan NULL; el export devuelve `null` para ellos).
- **[SEC-01/S-09]** `GET /me/export` conserva semántica GET: su único efecto secundario es el registro de auditoría (`AccountExported`), no una mutación de estado de negocio; la autenticación por cabecera Bearer neutraliza CSRF (la cookie es solo refresh, sin endpoints mutantes con cookie). Si una revisión futura exige semántica *safe* estricta, alternativa documentada: `POST /me/export`.
- Errores: ProblemDetails RFC7807 localizado ES/EN con los códigos de spec §7; `401` uniforme para estados inválidos del challenge (sin enumeración); `409` para reglas de negocio de 2FA; `422 LastActiveAdmin`.

## Dependencias, secretos y configuración

- Backend: **sin dependencias nuevas** (BCL). Web: `qrcode` (MIT) declarada por §9 en `specs/004-.../plan.md` (license-check CI). Mobile: ninguna.
- Secretos: `Identity:TwoFactor:EncryptionKey` (base64 32 bytes, env/KeyVault; validación al arranque; nunca valor por defecto en código; `deploy/` documenta la variable).
- Config nueva: `Identity:TwoFactor:EnforceForTenantAdmin` (default true; false en Development, D8), `Retention:DeactivatedUsers{Enabled=true, Days=90}` (`Days >= 1`).

## Compatibilidad, migración, despliegue y rollback

- Migración aditiva en una ola (sin tocar columnas existentes); login no breaking; contratos 002/003 intactos salvo el flag añadido.
- Rollback: revertir el PR; la migración es aditiva y no hay datos dependientes en producción.
- Despliegue: establecer `Identity:TwoFactor:EncryptionKey` en el entorno antes de arrancar; sin pasos manuales de datos.

## Estrategia de pruebas

- **Unitarias**: invariantes de dominio (challenge único, 5 fallos, recovery un solo uso, `TwoFactorMandatory`, `Anonymize`); handlers con fakes; vectores RFC 6238 y Base32.
- **Integración**: flujos US-1…US-8 dual-BD (Postgres + SQL Server, Testcontainers); gates con allowlist; challenge un solo uso.
- **Negativas/autorización**: token usado/expirado/ajeno → `401` idéntico; 5 fallos → `403 TwoFactorLocked`; rate-limits smoke; admin invitado con doble gate (precedencia); export sin datos de terceros; **[SEC-01]** deadlock S-01 resuelto (ambos flags → change-password 200 → setup 200 → gate levantado), job-vs-reactivación (S-03), doble verify con el mismo recovery code → 1 sesión (S-05), 2FA desactivada entre login y verify → 401 (S-11), `422 LastActiveAdmin` alcanzable (H-17).
- **Seguridad estática**: secretos/PII ausentes de logs y auditoría (tests); escáner `IgnoreQueryFilters` (H1) para la ruta del job; license-check; **[SEC-01/S-12]** test de anonimización que escanea los diffs históricos del actor buscando el email en claro (si aparece: scrub dirigido o aceptación documentada en triage).
- **Seguridad dinámica/dispositivo/infraestructura**: DAST y validación de la clave en el despliegue real quedan registrados como `PENDING_DYNAMIC_TEST` (no PASS).

## Requisitos OWASP

| Requisito | Estándar/versión/ID | Componente | Criterio de aceptación |
|---|---|---|---|
| Segundo factor (TOTP) | ASVS 5.0.0 — **V6.3.3, V6.5.1, V6.5.3, V6.5.5** (contrastados por CI-01/T14 contra el CSV vendido) | Api/Infrastructure | RFC 6238 con vectores en verde; secreto cifrado en reposo |
| Protección anti-fuerza bruta | ASVS 5.0.0 — **V6.6.3, V2.4.1, V6.3.1** (contrastados por CI-01/T14) | Api | Rate-limits + lock de challenge + techo por IP (S-08) en tests |
| Almacenamiento de secretos | ASVS 5.0.0 — **V11.3.2, V11.3.3, V11.3.4, V11.1.1** (contrastados por CI-01/T14); CIS motor (NOT_VERIFIABLE desde el repo) | Infrastructure | AES-GCM; clave externa validada al arranque; nonce/tag con test |
| Gestión de sesión (challenge opaco) | ASVS 5.0.0 — **V7.2.3, V7.2.2, V7.1.2** (contrastados por CI-01/T14) | Api/Application | 401 idéntico (usado/expirado/ajeno), 5 min, máx. 1 activo, entropía ≥128 bits (S-07), FailedCount atómico (H-06) |
| Privacidad RGPD (acceso/supresión) | ASVS 5.0.0 — **V14.2.7 (L3), V14.1.1, V14.2.4** (contrastados por CI-01/T14; export sin requisito directo, cubierta por retención/supresión) | Api/Application | Export auto-contenido; anonimización transaccional con rollback probado; scan de diffs (S-12) |
| Challenge móvil | MASVS v2 **categorías/controles MASVS-AUTH-1, MASVS-STORAGE-1, MASVS-STORAGE-2, MASVS-PRIVACY-1** + **MASWE-0024** (contrastados por CI-01/T14 contra fuentes vendidas v2.1.0/MASWE @16bf1375) | Mobile | Challenge no persistido más allá del flujo; Jest; verificación dinámica de dispositivo en PENDING_DYNAMIC_TEST |

## Riesgos residuales y decisiones pendientes

- Usuario sin dispositivo y sin códigos de recuperación queda bloqueado (MVP: documentado; recuperación por Admin fuera de alcance).
- Rotación de la clave de cifrado TOTP y de claves JWT: deuda de plataforma.
- Efectividad real de rate-limits en topología multi-instancia (Redis): pendiente de prueba dinámica, heredada de 003.
- `EnforceForTenantAdmin=false` en Development es una decisión deliberada (D8); revisar antes de producción (el default es true).
- DAST y pruebas de dispositivo: `PENDING_DYNAMIC_TEST`, registrados en el triage; no cuentan como PASS.
- **[SEC-01/S-04 — decisión adoptada y confirmada por el usuario (2026-12-12)]** backfill conservador `DeactivatedAt = NOW()` para memberships desactivadas pre-004 (reloj de retención arranca en el despliegue); alternativa descartada: documentar como excepción (requeriría aprobación humana formal).
- **[SEC-01/S-10 — decisión explícita]** sin rechazo de reuso del TOTP dentro de la ventana (último timestep no se guarda); aceptable a L2 por rotación de 30 s + rate-limit.
- **[SEC-01/S-08]** techo por IP sobre `verify` mitiga el DoS, pero la efectividad multi-instancia sigue `PENDING_DYNAMIC_TEST` (deuda 003).
- **[SEC-01/S-12]** diffs históricos de auditoría pueden contener el email de usuarios borrados: la verificación depende del test de BE-05; si aparece, scrub dirigido o aceptación documentada con responsable.
- **[SEC-01 — acción legal]** la base de tratamiento (interés legítimo/deber legal) de IP/UA en auditoría tras anonimización debe argumentarse en el registro de tratamientos RGPD (documento legal, fuera del repo): acción registrada del orquestador.
- **[SEC-01 — contraste de IDs]** ✅ **CERRADO por CI-01/T14 (2026-12-14)**: fuentes oficiales vendidas en `scripts/data/` (ASVS 5.0.0 @ `v5.0.0_release`, MASVS v2.1.0, MASWE @ `16bf1375…`); tabla de abajo actualizada con los IDs `CONFIRMADO`; gate de CI (`owasp-id-gate` + `asvs-id-gate.mjs --negative-test`) es el árbitro permanente. Deuda registrada para AUD-01: el mapping archivado de 003 cita una numeración de capítulos ASVS contradictoria con el CSV oficial y un requisito del capítulo V4 con sección inexistente en 5.0.0 (la defectuosa «V-cuatro-punto-cinco») — corregir en el archivo antes de re-incluirlo en el escaneo. *(Nota: el literal del ID defectuoso se escribe aquí sin patrón de ID a propósito, porque el gate de prosa lo validaría como inexistente — es la demostración viviente de su utilidad.)*
- **[SEC-01/S-13]** KAT de HKDF pendiente de BE-03 (control estructural).
- **[ARCH-01/H-17]** el `422 LastActiveAdmin` de `DELETE /me` **sí es alcanzable por HTTP** (a diferencia de 003, donde caía antes en `409 SelfManagement`): el test del threat model es realizable; la consulta del invariante cubre **todas** las organizaciones del usuario, no solo la del token.
- **[ARCH-01/H-13]** prerequisito de WEB-01/MOB-01: los implementadores confirman el patrón real de `PasswordChangeGate`/`auth-middleware` (web) y `login-screen.tsx`/`session-store` (móvil) antes de construir el espejo (no verificado por ARCH-01 por límite de pasos).

## Registro de hallazgos ARCH-01 (incorporados 2026-12-12)

| ID | Severidad | Resumen | Dónde quedó |
|---|---|---|---|
| H-01 | MEJORA | Separación de claves: HKDF con etiquetas `totp-encryption`/`recovery-mac` | D6, BE-03 |
| H-02 | MEJORA | `AesGcm(key, 16)` tag explícito; nonce 12 bytes | D5, BE-03 |
| H-03 | MEJORA | Prioridad `TwoFactorRequired` en `TenancyAuthorizationHandler`; `SkipTwoFactorGateMetadata` separada; matriz de exenciones (export/delete sin exención de password-gate) | D7, spec US-3, BE-04 |
| H-04 | MEJORA | Snapshot proyectado en 2 sitios (`EfMembershipPermissionsResolver`, `DefaultMembershipResolver`); flag vía `IOptions` en Application | Flujo §3, BE-02/BE-04 |
| H-05 | MEJORA | Resultado de login extendido (`TwoFactorRequired/Token/ChallengeExpiresIn`); auditoría `TwoFactorChallengeIssued`, nunca `LoginFailed`; regresión S02/CO-011 declarada | Flujo §1, BE-02 |
| H-06 | MEJORA | `FailedCount++` atómico/versionado; rate-limit de verify con challenge inválido por IP+hash del token | Flujo §2, threat model, BE-02/T6 |
| H-07 | MEJORA | Anonimización cruza 2 raíces (excepción H3 documentada); DELETE /me desactiva todas las memberships; retención exige todas ≥ Days; usuario con 0 memberships funciona | D3, spec US-7/US-8, BE-02 |
| H-08 | NOTA | `DeactivatedAt` dentro de `Membership.Deactivate()`; mutación vía raíz `Organization` | D3, BE-01 |
| H-09 | MEJORA | `Anonymize(placeholder)` parametrizado (VO `Email` verificado); hash señuelo tipo `DummyHash` | D3, BE-01 |
| H-10 | MEJORA | Job: runner Infrastructure + adaptador Api; `IgnoreQueryFilters` solo en query de Memberships + entrada FQN en allowlist del escáner con test guardián; índice de apoyo (`Status`,`DeactivatedAt`) | Componentes, DB-01/BE-03/T6 |
| H-11 | NOTA | Flag afecta solo al cálculo de `TwoFactorRequired`, no a `TwoFactorMandatory` | D8, BE-02 |
| H-12 | MEJORA | `verify` con `AllowAnonymous()` explícito; `TwoFactorGateRequirement` en ambas políticas; 409/422 vía `TenancyProblemWriter`; kebab-case confirmado (`JsonSetup`) | Flujo §4, BE-04 |
| H-13 | MEJORA | Web/móvil no verificados por ARCH-01: prerequisito de confirmación de patrón en WEB-01/MOB-01 | Riesgos residuales, T7/T9 |
| H-14 | NOTA | Tick NoOp sin auditoría; comando por usuario anonimizado (actor sistema) | Componentes, BE-02 |
| H-15 | NOTA | Particiones de rate-limit por endpoint fijadas en tareas; 429+`Retry-After` | BE-02/BE-03 |
| H-16 | MEJORA | Puertos de lectura para export (`IAuditLogReader`, metadatos de refresh tokens); scope ampliado BE-02/BE-03 con ficheros compartidos — secuenciación estricta | Componentes, T3/T4 |
| H-17 | NOTA | `422 LastActiveAdmin` alcanzable por HTTP por primera vez; consulta cubre todas las orgs del usuario | Riesgos residuales, T6 |
| H-18 | MEJORA | Recovery codes: ≥50 bits (`xxxxx-xxxxx` A-Z0-9), normalización + `FixedTimeEquals` | D6, BE-03 |

Veredicto ARCH-01: **APROBADO CON CAMBIOS** — H-01, H-03, H-04, H-05, H-07 son de incorporación obligatoria antes de BE/DB; incorporados arriba y en spec/plan/tasks.

## Registro de hallazgos SEC-01 (Security Design Gate, incorporados 2026-12-12)

Veredicto: **GATE SUPERADO CON CAMBIOS** — S-01…S-05 obligatorios antes de BE/DB; incorporados todos.

| ID | Severidad | Resumen | Dónde quedó |
|---|---|---|---|
| S-01 | AVISO (bloqueante) | **Deadlock**: `/me/change-password` sujeta al gate de 2FA + `setup` sujeto al password-gate ⇒ admin invitado con ambos flags no puede completar ninguno | D7 (corregida: `change-password` exenta de ambos), spec US-3, delta two-factor, T5/T6 test |
| S-02 | AVISO | `AuditLogRecord` no tiene columnas IP/UA; el export las promete | Modelo de datos (columnas nullable nuevas en `AuditLogs` + captura), DB-01/T2, T3, delta privacy |
| S-03 | AVISO | Carrera job-vs-reactivación: candidato sin re-validación en transacción puede anonimizar un usuario activo | Componentes (re-chequeo en commit), threat model, spec US-8, BE-02/T6 test |
| S-04 | AVISO | Backfill NULL: usuarios desactivados pre-004 nunca expiran ⇒ deuda RGPD no cerrada | Opción (a) conservadora adoptada: `DeactivatedAt=NOW()` en migración + test dual-BD; decisión señalada al usuario |
| S-05 | AVISO | Consumo de recovery code no atómico: doble verify paralelo ⇒ 2 sesiones | D6 (UPDATE condicional/concurrency token), spec US-2, delta user-auth, BE-01/BE-05 test |
| S-06 | SUGERENCIA | Falta comparación en tiempo constante del código TOTP | D5 (`FixedTimeEquals` también en TOTP), BE-03 |
| S-07 | SUGERENCIA | Entropía del challenge sin fijar | D6 (≥128 bits, 32 bytes base64url, RNG), BE-02 test |
| S-08 | SUGERENCIA | Partición IP+hash se fragmenta con tokens aleatorios (sin techo por IP) | Flujo §2 (techo grueso ~100/min solo por IP), BE-02; multi-instancia sigue PENDING_DYNAMIC_TEST |
| S-09 | SUGERENCIA | GET con efecto de auditoría: RFC 9110 *safe* | Logging/auditoría (justificación documentada; alternativa POST documentada) |
| S-10 | SUGERENCIA | Reuso de código TOTP en ventana ±1 | Decisión explícita: NO implementar (L2 aceptable); riesgo residual documentado |
| S-11 | SUGERENCIA | Verify no re-valida `TwoFactorEnabled`/enrolamiento vigente | Flujo §2 (re-validación por BD), BE-02, test negativo BE-05 |
| S-12 | SUGERENCIA | Diffs históricos de auditoría pueden contener email de usuarios borrados | Estrategia de pruebas (test de scan en BE-05); scrub o aceptación si aparece |
| S-13 | SUGERENCIA | HKDF: modo completo, salt, info=etiqueta, KAT | D6, BE-03 |

Pruebas pendientes (nunca PASS): timing side-channels de `verify`; rate-limits multi-instancia (incl. techo por IP, S-08); DAST de los endpoints nuevos; pruebas de dispositivo móvil (MAS-L2); concurrencia job-vs-reactivación y doble-verify bajo carga real dual-BD; validación de la clave de cifrado en despliegue real; CIS del motor (NOT_VERIFIABLE); contraste de IDs ASVS 5.0.0/MASWE (tarea humana/CI antes de AUD-01).

Cierre del gate: superado cuando S-01…S-05 (incorporados) y los tests asociados pasen en verde en implementación; la tabla de IDs queda con contraste pendiente como prerrequisito explícito de AUD-01.
