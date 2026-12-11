# Lenguaje ubicuo de Fixedfy

Glosario de términos compartidos por producto, dominio, API, web, móvil y documentación.
Cuando un término aparezca en código, specs, UI o conversaciones debe significar exactamente lo
aquí descrito. Las fuentes normativas son `README.md`, `AGENTS.md` y las specs aprobadas en
`openspec/specs/**`; este documento las resume para evitar sinónimos ambiguos.

> Convención: los identificadores técnicos se mantienen en inglés (tipos, claims, cabeceras,
> nombres de tabla). La descripción va en español. Toda UI/i18n mantiene ES y EN (AGENTS §8).

## Identidad y multi-tenancy

| Término | Definición |
|---|---|
| **Tenant / Organization** | Organización cliente de Fixedfy. Aísla datos, usuarios, configuración y cuotas. En código: `Organization`; en tokens y tablas: `TenantId` / `tenant_id`. |
| **TenantId** | GUID de la organización. **Autoridad única:** el claim `tenant_id` de un access token válidamente firmado. Nunca se acepta del cuerpo, query, `X-Tenant-Slug` ni de cualquier valor controlado por el cliente (AGENTS §3 y §15). |
| **TenantSlug** | Identificador legible de la organización (p. ej. `test-tenant`). Puede viajar en `X-Tenant-Slug`, pero solo como comprobación de consistencia contra el claim `tenant_slug`; no es fuente de autoridad. |
| **Membership** | Relación entre un `User` y una `Organization` con rol y estado: `{UserId (único global en MVP), OrganizationId, Role, Status, PasswordChangeRequired}`. Entidad hija de la raíz `Organization`. Desde spec 003 es **la única fuente de pertenencia, rol y tenant**: `User.TenantId` quedó retirado (migración `RemoveUserTenantId`) y login/refresh derivan `tenant_id`/`tenant_slug` de la membership activa resuelta en BD. |
| **Provisioning** | Alta self-service de una organización con su fundador `TenantAdmin`: `POST /api/v1/organizations` (anónimo, rate-limit 5/60 min por IP donde los `409` también consumen cuota). Crea en una **única transacción** `Organization` + `User` + `Membership(Active, TenantAdmin)`. Respuesta `201` **sin** cabecera `Location` (no existe GET de organización en MVP). |
| **Slug** | Identificador de organización validado por Value Object: `^[a-z0-9](?:[a-z0-9-]{1,48}[a-z0-9])$`, único por índice de BD, con reservados (`api`, `admin`, `www`, `mail`, `static`, `auth`, `support`, `help`, `app`). **Inmutable** en spec 003 (por eso el guard no requiere lookup por petición). En carrera, el constraint único es el árbitro: `409 SlugTaken`, nunca `500`. |
| **Aislamiento multi-tenant** | Garantía de que ninguna consulta, comando, caché, fichero, exportación o proceso en segundo plano devuelve datos de otra organización. Se implementa con filtros globales EF **y** validaciones explícitas; los filtros no son la única defensa. Verificado con datos reales (batería A-no-ve-B dual-BD) y con escáner de `IgnoreQueryFilters` cuya allowlist va por **nombre de tipo completo** (solo los resolvers de plataforma pre-autenticación). |
| **Tenant context** | `ITenantContext`: contexto de la petición resuelto desde el usuario autenticado. `JwtTenantContext` lee el claim `tenant_id`; sin identidad autenticada devuelve `null` y el filtro EF no coincide con ninguna fila (fallo seguro). |
| **Gate de primer login / PasswordChangeRequired** | Mientras la membership tenga `PasswordChangeRequired = true` (invitado recién creado o usuario con cambio pendiente), **todo** endpoint autenticado responde `403` con `code: PasswordChangeRequired`, salvo la allowlist mínima `POST /api/v1/me/change-password`, `auth/refresh` y `auth/logout`. Se aplica como *fallback policy* + metadata por endpoint (nunca por ruta), con snapshot único de membership por petición. |

## Autenticación

| Término | Definición |
|---|---|
| **AccessToken** | JWT firmado con RS256 (`ValidAlgorithms` fijo a RS256), vida 15 minutos por defecto (`Auth:AccessTokenMinutes`). Claims: `sub` (UserId), `tenant_id`, `tenant_slug` (desde spec 003, resuelto de BD en la emisión), `jti`, `iat`, `exp`, `iss`, `aud`. **No** lleva rol ni permisos: la autoridad operativa es la membership en BD por petición. Se envía en `Authorization: Bearer <token>` y se mantiene en memoria en los clientes; nunca en `localStorage` ni en la URL. |
| **RefreshToken** | Token opaco de 32 bytes (base64url) con vida 7 días por defecto (`Auth:RefreshTokenDays`). Se transporta **solo** en la cookie `refreshToken` (`HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth`). En BD se guarda únicamente su SHA-256. |
| **Rotación de refresh token** | Cada `POST /api/v1/auth/refresh` consume el token presentado, lo marca revocado y emite uno nuevo. El anterior queda encadenado mediante `PreviousTokenHash`. |
| **TokenReused** | Detección de robo/reuso: si se presenta un refresh token ya consumido/revocado, se revoca **toda la cadena** del usuario, se responde `401` con `code: TokenReused` y se exige login completo. |
| **RefreshExpired** | El refresh token presentado superó su `ExpiresAt`. Responde `401` con `code: RefreshExpired` y borra la cookie. |
| **Login** | `POST /api/v1/auth/login` con email y contraseña. Devuelve access token y establece la cookie de refresh; no revela si el email existe. |
| **Logout** | `POST /api/v1/auth/logout`. Revoca el refresh token actual y borra la cookie; `?all=true` revoca todas las sesiones del usuario. Los access tokens son stateless y expiran en ≤15 min. |
| **Revocación por cierre de pertenencia** | Además del logout, se revocan **todos** los refresh tokens del usuario cuando: completa su primer cambio de contraseña (`FirstPasswordChange`) o su membership pasa efectivamente a `Deactivated` (`MemberDeactivated`, dentro de la misma transacción del `PATCH /users`). Un token revocado responde `401 TokenReused`; reactivar al miembro **no** revive la sesión: exige login nuevo. |
| **Membership activa / NoActiveMembership** | Un usuario sin organización activa no puede iniciar sesión: `403` con `code: NoActiveMembership`. |
| **PasswordHash** | Hash Argon2id autodescriptivo (`argon2id$...`) con parámetros OWASP: 64 MiB de memoria, 3 iteraciones, paralelismo 4 y sal de 16 B. Nunca se almacena ni se registra la contraseña en claro. |
| **Password (VO)** | Value Object de Domain con la política de contraseña: ≥8 caracteres con mayúscula, minúscula, dígito y símbolo (longitud máxima 128). Es el **árbitro de la regla**; FluentValidation y el espejo de UI (`lib/password-policy.ts`) validan forma y UX, no sustituyen la política. Su `ToString()` está protegido: nunca revela el valor. |
| **ChangeOwnPassword** | `POST /api/v1/me/change-password` (autenticado, siempre exenta del gate). Verifica la contraseña actual contra el hash Argon2id, aplica la política a la nueva (`400 WeakPassword`), responde `204`, limpia `PasswordChangeRequired`, marca la membership `Active` si estaba `Invited` y **revoca los demás refresh tokens**. Rate-limit 5/min **por usuario y por IP**. Un fallo **no** incrementa el lockout de login. |

## Protección de credenciales

| Término | Definición |
|---|---|
| **Lockout** | Bloqueo temporal de la cuenta tras `Auth:LockoutMaxAttempts` (5) fallos consecutivos. `LockoutEnd = now + Auth:LockoutWindowMinutes` (15 min). Mientras dura, el login responde `403` con `code: AccountLocked` y `retry-after-seconds`; no se valida la contraseña. Un login correcto resetea el contador; al expirar se desbloquea automáticamente. |
| **RateLimit** | Ventana deslizante por IP + email sobre `POST /api/v1/auth/login`: `Auth:RateLimitLoginMax` (10) intentos por `Auth:RateLimitWindowMinutes` (15 min). Al exceder: `429` con `Retry-After`; no se procesan credenciales. Especificado además sobre `POST /api/v1/organizations` (5/60 min por IP, donde los `409` también consumen cuota) y `POST /api/v1/me/change-password` (5/min **por usuario y por IP**). El contador se serializa por partición (un fallo concurrente no permite superar el techo); en topología multi-instancia requiere almacén compartido (Redis) como requisito de despliegue. |
| **Fail-closed** | Si el almacén del rate limiter no está disponible, la autenticación se deniega (`503`, `code: RateLimiterUnavailable`) en lugar de permitir el bypass. |
| **InvalidCredentials** | Respuesta única para contraseña incorrecta y usuario inexistente: `401` con el mismo `detail`, sin filtrar la existencia del email. |

## Contratos y errores

| Término | Definición |
|---|---|
| **ProblemDetails** | Cuerpo de error RFC 7807 (`application/problem+json`). Fixedfy añade la extensión `code` y `trace-id`; nunca incluye detalles técnicos ni PII en 5xx. |
| **Código de error (`code`)** | Identificador estable y legible para el cliente (`InvalidCredentials`, `AccountLocked`, `RefreshExpired`, `TokenReused`, `MissingRefreshToken`, `RateLimitExceeded`, `NoActiveMembership`, `ValidationFailed`, `QuotaExceeded`, y desde spec 003 `SlugTaken`, `InvalidSlug`, `EmailNotAvailable`, `SelfManagement`, `LastActiveAdmin`, `PasswordChangeRequired`, `WeakPassword`, `UserNotFound`, `Forbidden`). No es un texto para mostrar; la UI lo traduce. |
| **EmailNotAvailable** | `409` único para «este email no se puede usar aquí»: cubre tanto «ya es miembro de esta organización» como «pertenece a un usuario de **otra** organización», **sin distinguir la causa** ni revelar la organización ajena (F-01). El índice único global es el árbitro ante carreras; nunca `500`. |
| **SelfManagement** | `409` del `PATCH /api/v1/users/{id}` cuando el actor se modifica a sí mismo (estado o rol): evita que un admin se autociegue el acceso. |
| **LastActiveAdmin** | `422` cuando la mutación dejaría a la organización sin ningún `TenantAdmin` activo. Se evalúa **sobre la combinación resultante** de `status` + `role` del PATCH, no campo a campo (H11). |
| **ValidationFailed** | `400` producido por el `ValidationBehavior` global con `errors` agrupados por campo en kebab-case. |
| **kebab-case** | Convención JSON de toda la API (`access-token`, `expires-in`, `trace-id`). No se usan camelCase ni PascalCase en el contrato HTTP. |
| **AuditLog** | Registro de auditoría `{tenant, actor, action, entity, diff, at}`. Acciones de auth: `LoginSuccess`, `LoginFailed`, `TokenRefreshed`, `Logout`, `AccountLocked`. Acciones de tenancy (spec 003): `OrganizationProvisioned`, `MemberInvited`, `MemberActivated`, `MemberDeactivated`, `MemberRoleChanged`, `FirstPasswordChanged` (+ sus variantes `…Failed` en intentos fallidos, con valor forense). El `diff` puede incluir IP, user-agent y rol/estado anterior→nuevo, **nunca** email, contraseña, hash ni tokens, y queda truncado de forma JSON-segura a 2048. La tabla está sujeta al aislamiento por tenant en lectura (filtro explícito de entidad): un lector del tenant A no ve filas de B ni huérfanas. |

## Persistencia y plataforma

| Término | Definición |
|---|---|
| **DB agnóstica** | El modelo se define con EF Core y configuraciones `IEntityTypeConfiguration`; Postgres y SQL Server comparten migraciones. SQLite solo se admite en Development/Test. |
| **Migración** | Cambio versionado del esquema EF, aplicado de forma no destructiva y **agnóstico de motor** (solo `MigrationBuilder`, dual Postgres/SQL Server). `AddIdentitySchema` crea `Users`, `RefreshTokens` y `AuditLogs`; `AddTenancySchema` (ola 1) crea `Organizations` y `Memberships` con índices únicos y traslada solo el tenant del seed; `RemoveUserTenantId` (ola 2) retira la columna. Limitación documentada en el snapshot: EF no serializa query filters ni converters, por lo que el gate de CI `has-pending-model-changes` cubre deriva de **esquema**, no de filtros (esos los protegen los tests). |
| **Outbox** | Cola local del móvil para crear tickets sin conexión y sincronizar al reconectar (spec posterior). |
| **Quota / QuotaExceeded** | Límites configurables por plan (`maxUsers`, `maxTicketsPerMonth`, `maxStorageBytes`, `slaPremium`). Al exceder: `403` con `code: QuotaExceeded`. Ticketing solo conoce `IQuotaGuard`, nunca Billing. |

## Gestión de usuarios (spec 003)

| Término | Definición |
|---|---|
| **Invitación** | Alta de un usuario en la propia organización por un `TenantAdmin`: `POST /api/v1/users` con `email`, `role` e `initial-password` (contraseña temporal fijada por el admin, sin email — llega en spec 009). Crea `User` + `Membership(Status=Invited, PasswordChangeRequired=true)`. Respuesta `201` + `Location`. |
| **Status de membership** | `Invited → Active ⇄ Deactivated`. `Invited` solo permite login para el primer cambio de contraseña (gate). `Deactivated` corta el acceso al instante (resolución por BD) y **revoca los refresh tokens** del miembro. |
| **Gestión (PATCH de usuario)** | `PATCH /api/v1/users/{id}` con `status` y/o `role`: exige **al menos un campo**, se aplica de forma **atómica** en una única mutación auditada, permite cambiar el rol de un `Invited`, y evalúa el último admin sobre la combinación resultante. `409 SelfManagement` si el actor es el propio usuario; `404` para ids de otra organización (sin revelar existencia). |
| **Techo de paginación** | `GET /api/v1/users?page&pageSize` devuelve `X-Total-Count`; `pageSize` se **clampea a 100** (F-06) y `0`/negativo es `400`. |

## Roles y permisos (referencia)

| Término | Definición |
|---|---|
| **PlatformAdmin** | Administración de la plataforma (organizaciones, planes globales). |
| **TenantAdmin** | Rol de `Membership` (`Role = TenantAdmin`): administrador de una organización — usuarios y membresías, categorías, estados, prioridades, SLA. Obligatorio ≥1 activo si la organización está activa (invariante de dominio). |
| **Agent** | Rol de `Membership`: personal que atiende tickets. |
| **Reporter / EndUser** | Rol de `Membership`: usuario que crea y sigue sus propios tickets. |
| **Permiso** | Autorización granular (`User:List`, `User:Invite`, `User:Manage`, `Tenant:Configure`, `Incident:*`, `Report:View`). Se autoriza **por permiso**, nunca por string de rol ni por claims del token: la política se resuelve por petición contra la membership activa en BD (con `Status=Active` y organización activa), de modo que desactivar o degradar corta el acceso sin esperar a que expire el token. |
| **Negación por defecto** | Un endpoint autenticado **sin** política de permiso explícita queda denegado por la *fallback policy* del host (no depende de que el autor del endpoint recuerde añadirla). |

## Referencias

- `AGENTS.md` §3 (multi-tenant y seguridad), §8 (i18n), §9 (OSS), §14-§16 (ASVS/MAS).
- `openspec/changes/identity-auth/specs/identity/user-auth/spec.md` (contrato de autenticación).
- `openspec/specs/identity/tenancy-rbac/`, `openspec/specs/identity/user-auth/`, `openspec/specs/multi-tenant-foundation/`, `openspec/specs/data-platform/`, `openspec/specs/quota-guard/`.
