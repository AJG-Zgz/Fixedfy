# Design

## Context

Ver `proposal.md` — Why. Estado actual: spec 001 entrega plataforma base (DI, EF agnóstico, health, ProblemDetails, i18n scaffolding, Serilog JSON, CI dual-BD). No existe modelo de usuario, tabla de refresh tokens, firma JWT, ni endpoints de auth. La spec 002 introduce la **primera entidad de dominio real** (`User`) y el **primer flujo con escritura en BD**, por lo que define los patrones que replicarán specs posteriores (003, 004, 005…).

## Goals / Non-Goals

**Goals:**
- Implementar `POST /api/v1/auth/login|refresh|logout` con JWT RS256 (access 15 min) + refresh rotativo httpOnly 7 días.
- Hash Argon2id (parámetros OWASP: `memory=64MB`, `iterations=3`, `parallelism=4`, `salt=16B`).
- Account lockout: 5 fallos → 15 min; rate limit login: 10 req/IP/15 min (sliding window).
- Derivar `tenant_id` **solo** desde membership del usuario autenticado (claim en access token).
- Auditoría `LoginSuccess/Failed/TokenRefreshed/Logout/AccountLocked` vía pipeline MediatR.
- Migración EF agnóstica (Postgres + SQL Server) con `User`, `RefreshToken`, índices únicos por `Email+TenantId`.
- i18n ES/EN en `.resx` (backend) y `es.json`/`en.json` (web/móvil) con job CI de paridad.
- Tests: unit (reglas), integración dual-BD, aislamiento tenant (A no ve B), rate limit, lockout, rotación/reuso de refresh.

**Non-Goals:**
- Aprovisionamiento de `Organization` / `Membership` (spec 003).
- RBAC / políticas de permiso (spec 003).
- 2FA TOTP / códigos de recuperación (spec 004).
- RGPD export/delete (spec 004).
- SSO/OIDC, login social, magic links, device trust (roadmap v1.1+).
- Refresh token en Authorization header (solo cookie httpOnly).

## Decisions

### 1. Arquitectura: CQRS + MediatR en `Application/Identity`

| Comando/Query | Handler | Puerto / Repositorio | Evento de dominio |
|---|---|---|---|
| `LoginCommand(email, password, ip, ua)` | `LoginHandler` | `IUserRepository`, `IPasswordHasher`, `IRefreshTokenStore`, `IRateLimiter`, `IJwtTokenGenerator` | `UserLoggedIn`, `LoginFailed` |
| `RefreshCommand(refreshToken, ip, ua)` | `RefreshHandler` | `IRefreshTokenStore`, `IJwtTokenGenerator` | `TokenRefreshed`, `TokenReused` |
| `LogoutCommand(refreshToken?, allDevices?)` | `LogoutHandler` | `IRefreshTokenStore` | `UserLoggedOut` |

**Regla**: ningún handler toca `DbContext` directamente; solo puertos. `IUserRepository` expone `GetByEmailAsync(email, tenantId?)` — el `tenantId` **no** viene del cliente; en login el tenant se resuelve tras validar credenciales (ver decisión 3).

### 2. Modelo de datos (migración `AddIdentitySchema`)

```csharp
// User (tabla Users)
public class User : Entity<UserId>
{
    public Email Email { get; private set; }           // VO, único por tenant
    public PasswordHash PasswordHash { get; private set; } // VO Argon2id
    public Guid TenantId { get; private set; }         // FK → Organization (spec 003), nullable en 002 (seed dev)
    public bool IsActive { get; private set; }
    public int AccessFailedCount { get; private set; }
    public DateTimeOffset? LockoutEnd { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }
}

// RefreshToken (tabla RefreshTokens)
public class RefreshToken : Entity<RefreshTokenId>
{
    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; }      // SHA-256 del token opaco
    public string? PreviousTokenHash { get; private set; } // para detección de reuso
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevokedReason { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
}
```

**Índices**: `UX_Users_Email_TenantId (Email, TenantId)`, `IX_RefreshTokens_UserId`, `IX_RefreshTokens_TokenHash` (lookup O(1) en refresh).

**EF agnóstico**: `IEntityTypeConfiguration<User>` + `RefreshToken` en `Infrastructure/Persistence/Configurations/`. Sin SQL específico de motor. `DateTimeOffset` UTC vía `IDateTimeProvider`.

### 3. Derivación del `tenant_id` confiable (crítico para multi-tenancy)

En **login**: el usuario provee solo email+password. El handler busca `User` por `Email` **sin filtro de tenant** (único global por email en 002; en 003 será único por `(Email, TenantId)`). Una vez validado Argon2id y lockout, se obtiene la `Membership` activa del usuario (spec 003) → `OrganizationId` → claim `tenant_id` en access token. En 002 (sin Membership aún) se usa el `TenantId` directo del `User` (seed dev `test-tenant`).

En **refresh**: el access token nuevo se firma con el **mismo** `tenant_id` que el token previo (claim copiado), sin re-consultar BD. Esto evita race conditions y permite rotación stateless.

En **cualquier endpoint posterior**: `JwtTenantContext` (ya existe en 001) lee `tenant_id` del claim validado por firma RS256. **Nunca** se confía en `X-Tenant-Slug` ni body como fuente de autoridad.

### 4. JWT y firma RS256

- **Clave**: RSA 2048 bits (dev: generada al arranque y persistida en archivo; prod: Azure Key Vault / AWS KMS / HSM, rotación automática).
- **Access token**: `iss=Fixedfy`, `aud=FixedfyApi`, `sub=UserId`, `tenant_id=OrganizationId`, `exp=now+15m`, `iat`, `jti`.
- **Refresh token**: token opaco 32 bytes (base64url) enviado en cookie; guardamos **SHA-256** en BD. Rotación: al consumir, se genera nuevo token opaco, se hashea, se guarda con `PreviousTokenHash = hash anterior`. Si llega un `TokenHash` que coincide con `PreviousTokenHash` → **TokenReused** → revocación en cascada de toda la cadena del usuario.

### 5. Rate limiting y lockout

| Mecanismo | Ámbito | Implementación |
|---|---|---|
| Login rate limit | IP + email (sliding window 15 min, max 10) | `IRateLimiter` con `IDistributedCache` (Redis en prod, `MemoryDistributedCache` en dev/tests). Key: `ratelimit:login:{ip}:{emailNormalized}`. |
| Account lockout | Por usuario | Campos `AccessFailedCount`, `LockoutEnd` en `User`. Tras 5 fallos → `LockoutEnd = now + 15 min`. Login exitoso resetea contador. Desbloqueo automático al expirar `LockoutEnd`. |

**Fail-closed**: si `IRateLimiter` falla (Redis caído), **deniega** la petición (`503` ProblemDetails `code: RateLimiterUnavailable`). No se permite bypass.

### 6. Auditoría

Pipeline behavior `AuditingBehavior<TRequest, TResponse>` en MediatR (registrado en `Application/Identity`) que, para comandos de auth, publica `AuditLog` vía `IAuditLogger` (puerto → implementación EF en `Infrastructure`). `diff` incluye: `ip`, `userAgent`, `failureReason` (para fallos), `deviceId` (opcional, header `X-Device-Id`). **Nunca** email/password/token en `diff`.

### 7. i18n

- Backend: `Resources/AuthTexts.{es,en}.resx` con `IStringLocalizer<AuthTexts>` inyectado en handlers. Claves: `InvalidCredentials`, `AccountLocked`, `RefreshExpired`, `TokenReused`, `MissingRefreshToken`, `RateLimitExceeded`, `NoActiveMembership`, `ValidationError`.
- Frontend/móvil: `features/auth/locales/{es,en}.json` con mismas claves. Job CI `i18n-parity` compara conjuntos de claves.

### 8. Frontend-web: `features/auth/`

- `LoginPage.tsx`: formulario `react-hook-form` + `zod` (email, password, rememberMe). Submit → `POST /login` → guarda `accessToken` en memoria (React Query `AuthContext`), cookie httpOnly la gestiona el navegador.
- `useAuth()` hook: expone `accessToken`, `isAuthenticated`, `login()`, `logout()`, `refresh()`. Interceptor `api-client` añade `Authorization: Bearer <accessToken>` y en `401` llama `refresh()` una vez; si falla → redirige a `/login`.
- `AuthProvider` en `App.tsx` inicializa sesión al cargar (intenta refresh silencioso).

### 9. Móvil: `src/screens/login-screen.tsx` + `src/session-store/`

- `SessionStore` usa `expo-secure-store` para guardar `accessToken` (memoria) y `refreshToken` **no** se guarda (la cookie la gestiona `expo-constants`/`fetch` con `credentials: 'include'`). En 002 el refresh token viaja en cookie; `SessionStore` solo expone `accessToken` y método `refresh()` que llama `POST /refresh` con `credentials: 'include'`.
- Lint gate existente (`mobile/scripts/check-session-gate.mjs`) verifica que no hay acceso directo a `SecureStore` fuera de `session-store`.

### 10. Configuración y secrets

```json
// appsettings.json (secrets fuera: Key Vault / env)
{
  "Jwt": { "Issuer": "Fixedfy", "Audience": "FixedfyApi", "SigningKeyId": "rsa-2026-11" },
  "Auth": { "LockoutMaxAttempts": 5, "LockoutWindowMinutes": 15, "RateLimitLoginMax": 10, "RateLimitWindowMinutes": 15 },
  "Argon2": { "MemoryKb": 65536, "Iterations": 3, "Parallelism": 4, "SaltSize": 16 }
}
```

### 11. Dependencias añadidas por esta spec (política OSS, AGENTS §9)

| Paquete | Versión | Licencia | Justificación / alternativa OSS |
|---|---|---|---|
| `Konscious.Security.Cryptography.Argon2` | 1.3.1 | MIT | Implementación Argon2id en .NET; no existe en BCL. |
| `System.IdentityModel.Tokens.Jwt` | 7.1.2 | MIT | Emisión/validación JWT RS256; estándar de facto .NET. |
| `Microsoft.AspNetCore.Authentication.JwtBearer` | 8.0.x | MIT | Middleware oficial para `UseAuthentication` con JWT Bearer en la API. Se añade en `Fixedfy.Api` (capa HTTP); no introduce dependencia de ASP.NET en Application/Domain. |
| `react-hook-form` | 7.92.0 | MIT | Formularios web y móvil (AGENTS §5). Alternativa OSS: Formik (más peso y menos rendimiento); RHF es el estándar del ecosistema React. |
| `zod` | 4.6.7 | MIT | Validación de esquemas en cliente (AGENTS §5). Alternativa OSS: yup (peor tipado TS); zod es el validador con tipos inferidos. |
| `@hookform/resolvers` | 7.0.10 | MIT | Puente oficial RHF↔zod; sin él habría que duplicar la validación. |
| `expo-secure-store` | ~58.0.3 | MIT | Keychain (iOS) / Keystore (Android) para el access token móvil (AGENTS §5). Alternativa OSS: `expo-sqlite`+cifrado manual (más superficie de error); SecureStore es el módulo oficial del SDK. Solo se importa desde `src/session-store/**`. |

`THIRD-PARTY-NOTICES.md` y el job `license-check` se actualizan en la tarea 7.2.

### 12. Convención de payload HTTP

Los DTO de los endpoints de auth se serializan con la política global **kebab-case** (`JsonSetup.Naming`, AGENTS §4), igual que el resto de la API (`access-token`, `expires-in`, `retry-after`). El ejemplo camelCase de `spec.md` es ilustrativo del contenido, no del casing: prevalece la convención transversal ya verificada por los tests existentes. Los nombres de cookie y cabeceras HTTP (`refreshToken`, `Retry-After`, `Accept-Language`) no se alteran.

### 13. Aislamiento multi-tenant verificable en spec 002

La tarea 4.2 pide textualmente «tenant B no ve usuario de A en BD (query filter)». En 002 el agregado `User` expone `TenantId` (`Guid?`), **no** `OrganizationId`, por lo que `TenantModelConvention` no le aplica filtro global; además el email es único **global** (decisión §3) porque el login es pre-autenticación y no recibe tenant. Consecuencias fijadas:

- El aislamiento de 002 se verifica en lo que el contrato sí garantiza: (a) el claim `tenant_id` del access token sale de la membership/`User.TenantId`, nunca de entrada del cliente; (b) el `RefreshToken` persistido lleva `TenantId` y el refresh no acepta tenant por cuerpo, query ni cabecera —`X-Tenant-Slug` incoherente se corta con 403 antes del endpoint—; (c) un `tenant-id` extra en el body de login se ignora.
- El test de «query filter oculta filas de otro tenant» se escribirá con la primera entidad de negocio con `OrganizationId` (spec 003, p. ej. tickets). No se inventa una columna `OrganizationId` en `Users` solo para satisfacer la redacción de la tarea.
- `EfUserRepository.FindByEmailAsync` queda limitado a email exacto normalizado y único global; si 003 introduce memberships, el login pasará a requerir contexto de tenant/slug y este contrato se revisará en su spec.

## Risks / Trade-offs

| Riesgo | Mitigación |
|---|---|
| **Rotación de refresh token en múltiples pestañas** → race condition | Ventana de tolerancia: si refresh falla por `TokenReused` pero el access token actual sigue válido (< 15 min), el cliente reintenta login silencioso. Documentado en `design.md` y probado en test de integración. |
| **Clave RSA en dev en archivo** → no apto para prod | Generación automática en `Development` con persistencia en `%TEMP%/fixedfy-jwk.json`; en `Production` **requerido** `Jwt:SigningKeyPem` (Key Vault/env) y validado al cargar la clave (fallo en cerrado). |
| **Rate limiter en memoria en dev/tests** → no reproduce comportamiento distribuido | Tests de integración usan `MemoryDistributedCache`; test de carga real con Redis en CI nocturno (fuera de PR gate). |
| **Usuario sin membership en 002** → `tenant_id` del `User.TenantId` (seed) | En 003 se reemplaza por lookup de `Membership`; diseño preparado (puerto `IMembershipResolver`). |
| **Cookie `SameSite=Strict` rompe flujos cross-site legítimos** (p. ej. email magic link futuro) | En 002 solo login/password; `Strict` es correcto. Para magic links (v1.1) se usará endpoint dedicado con `Lax` + state/nonces. |

## Migration Plan

1. Migración EF `AddIdentitySchema` (agnóstica) → `dotnet ef migrations add AddIdentitySchema -p src/Fixedfy.Infrastructure -s src/Fixedfy.Api`.
2. Seed dev: `test-tenant` + `admin@fixedfy.test` / `Admin123!` (Argon2id) en `DevSeedRunner` (gate `SandboxEnvironments.IsSandbox`).
3. Clave RSA dev generada al arranque; prod: documento `deploy/JWT_KEY_ROTATION.md`.
4. Despliegue: `docker compose up -d` levanta API + Postgres + Mailhog; health `/health/ready` valida BD + migraciones aplicadas.
5. Rollback: `dotnet ef database update <prev>` + revertir imagen Docker; sin migraciones destructivas.

## Open Questions

1. **Refresh token en mobile**: ¿cookie httpOnly + `credentials: 'include'` funciona fiablemente en Expo (iOS/Android) o necesitamos header `Authorization: Bearer <refresh>`? → Validar en spike móvil antes de T1 implementación; decisión no cambia spec.
2. **Duración access token 15 min** vs **10 min** (ASVS L3): 15 min es L2; si auditoría exige L3 → reducir a 10 min (cambio solo config, sin spec).
3. **Invalidación de access token en logout global**: access tokens son stateless; logout global solo revoca refresh tokens. Access tokens expiran en ≤15 min. ¿Aceptable? → Sí para MVP; spec 015 (hardening) evaluará blocklist/token introspection si se requiere revocación inmediata.