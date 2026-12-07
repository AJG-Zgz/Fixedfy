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
| **Membership** | Relación entre un `User` y una `Organization` con roles/permisos. En spec 002 el tenant se deriva de `User.TenantId`; en spec 003 pasará a resolverse por la membership activa sin cambiar el puerto `IMembershipResolver`. |
| **Aislamiento multi-tenant** | Garantía de que ninguna consulta, comando, caché, fichero, exportación o proceso en segundo plano devuelve datos de otra organización. Se implementa con filtros globales EF **y** validaciones explícitas; los filtros no son la única defensa. |
| **Tenant context** | `ITenantContext`: contexto de la petición resuelto desde el usuario autenticado. `JwtTenantContext` lee el claim `tenant_id`; sin identidad autenticada devuelve `null` y el filtro EF no coincide con ninguna fila (fallo seguro). |

## Autenticación

| Término | Definición |
|---|---|
| **AccessToken** | JWT firmado con RS256, vida 15 minutos por defecto (`Auth:AccessTokenMinutes`). Claims: `sub` (UserId), `tenant_id`, `jti`, `iat`, `exp`, `iss`, `aud`. Se envía en `Authorization: Bearer <token>` y se mantiene en memoria en los clientes; nunca en `localStorage` ni en la URL. |
| **RefreshToken** | Token opaco de 32 bytes (base64url) con vida 7 días por defecto (`Auth:RefreshTokenDays`). Se transporta **solo** en la cookie `refreshToken` (`HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth`). En BD se guarda únicamente su SHA-256. |
| **Rotación de refresh token** | Cada `POST /api/v1/auth/refresh` consume el token presentado, lo marca revocado y emite uno nuevo. El anterior queda encadenado mediante `PreviousTokenHash`. |
| **TokenReused** | Detección de robo/reuso: si se presenta un refresh token ya consumido/revocado, se revoca **toda la cadena** del usuario, se responde `401` con `code: TokenReused` y se exige login completo. |
| **RefreshExpired** | El refresh token presentado superó su `ExpiresAt`. Responde `401` con `code: RefreshExpired` y borra la cookie. |
| **Login** | `POST /api/v1/auth/login` con email y contraseña. Devuelve access token y establece la cookie de refresh; no revela si el email existe. |
| **Logout** | `POST /api/v1/auth/logout`. Revoca el refresh token actual y borra la cookie; `?all=true` revoca todas las sesiones del usuario. Los access tokens son stateless y expiran en ≤15 min. |
| **Membership activa / NoActiveMembership** | Un usuario sin organización activa no puede iniciar sesión: `403` con `code: NoActiveMembership`. |
| **PasswordHash** | Hash Argon2id autodescriptivo (`argon2id$...`) con parámetros OWASP: 64 MiB de memoria, 3 iteraciones, paralelismo 4 y sal de 16 B. Nunca se almacena ni se registra la contraseña en claro. |

## Protección de credenciales

| Término | Definición |
|---|---|
| **Lockout** | Bloqueo temporal de la cuenta tras `Auth:LockoutMaxAttempts` (5) fallos consecutivos. `LockoutEnd = now + Auth:LockoutWindowMinutes` (15 min). Mientras dura, el login responde `403` con `code: AccountLocked` y `retry-after-seconds`; no se valida la contraseña. Un login correcto resetea el contador; al expirar se desbloquea automáticamente. |
| **RateLimit** | Ventana deslizante por IP + email sobre `POST /api/v1/auth/login`: `Auth:RateLimitLoginMax` (10) intentos por `Auth:RateLimitWindowMinutes` (15 min). Al exceder: `429` con `Retry-After`; no se procesan credenciales. |
| **Fail-closed** | Si el almacén del rate limiter no está disponible, la autenticación se deniega (`503`, `code: RateLimiterUnavailable`) en lugar de permitir el bypass. |
| **InvalidCredentials** | Respuesta única para contraseña incorrecta y usuario inexistente: `401` con el mismo `detail`, sin filtrar la existencia del email. |

## Contratos y errores

| Término | Definición |
|---|---|
| **ProblemDetails** | Cuerpo de error RFC 7807 (`application/problem+json`). Fixedfy añade la extensión `code` y `trace-id`; nunca incluye detalles técnicos ni PII en 5xx. |
| **Código de error (`code`)** | Identificador estable y legible para el cliente (`InvalidCredentials`, `AccountLocked`, `RefreshExpired`, `TokenReused`, `MissingRefreshToken`, `RateLimitExceeded`, `NoActiveMembership`, `ValidationFailed`, `QuotaExceeded`). No es un texto para mostrar; la UI lo traduce. |
| **ValidationFailed** | `400` producido por el `ValidationBehavior` global con `errors` agrupados por campo en kebab-case. |
| **kebab-case** | Convención JSON de toda la API (`access-token`, `expires-in`, `trace-id`). No se usan camelCase ni PascalCase en el contrato HTTP. |
| **AuditLog** | Registro de auditoría `{tenant, actor, action, entity, diff, at}`. Acciones de auth: `LoginSuccess`, `LoginFailed`, `TokenRefreshed`, `Logout`, `AccountLocked`. El `diff` puede incluir IP, user-agent y motivo del fallo, nunca email, contraseña ni tokens. |

## Persistencia y plataforma

| Término | Definición |
|---|---|
| **DB agnóstica** | El modelo se define con EF Core y configuraciones `IEntityTypeConfiguration`; Postgres y SQL Server comparten migraciones. SQLite solo se admite en Development/Test. |
| **Migración** | Cambio versionado del esquema EF, aplicado de forma no destructiva. `AddIdentitySchema` crea `Users`, `RefreshTokens` y `AuditLogs`. |
| **Outbox** | Cola local del móvil para crear tickets sin conexión y sincronizar al reconectar (spec posterior). |
| **Quota / QuotaExceeded** | Límites configurables por plan (`maxUsers`, `maxTicketsPerMonth`, `maxStorageBytes`, `slaPremium`). Al exceder: `403` con `code: QuotaExceeded`. Ticketing solo conoce `IQuotaGuard`, nunca Billing. |

## Roles y permisos (referencia)

| Término | Definición |
|---|---|
| **PlatformAdmin** | Administración de la plataforma (organizaciones, planes globales). |
| **TenantAdmin** | Administrador de una organización: categorías, estados, prioridades, SLA, usuarios y planes del tenant. |
| **Agent** | Personal que atiende tickets. |
| **Reporter / EndUser** | Usuario que crea y sigue sus propios tickets. |
| **Permiso** | Autorización granular (`Incident:Assign`, `User:Manage`, `Billing:Manage`…). Se autoriza por permiso, nunca solo por nombre de rol. |

## Referencias

- `AGENTS.md` §3 (multi-tenant y seguridad), §8 (i18n), §9 (OSS), §14-§16 (ASVS/MAS).
- `openspec/changes/identity-auth/specs/identity/user-auth/spec.md` (contrato de autenticación).
- `openspec/specs/multi-tenant-foundation/`, `openspec/specs/data-platform/`, `openspec/specs/quota-guard/`.
