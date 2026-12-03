# Proposal

## Why

El monorepo Fixedfy tiene la plataforma base (spec 001) pero carece de cualquier mecanismo de autenticación. Sin identidad no existe multi-tenancy real, no hay autorización, no hay auditoría trazable y no hay producto demostrable. Esta spec introduce el **contrato de autenticación** (login, refresh, logout) y los **tokens JWT** que derivan el `tenant_id` confiable para todo el sistema, sentando la base para RBAC (003) y 2FA/RGPD (004).

## What Changes

- **Nueva capacidad `identity/user-auth`**: endpoints `POST /api/v1/auth/login`, `POST /api/v1/auth/refresh`, `POST /api/v1/auth/logout`.
- **JWT access token 15 min** (RS256) + **refresh token rotativo 7 días** en cookie httpOnly `Secure; SameSite=Strict`.
- **Argon2id** para hash de contraseñas (parámetros OWASP recomendados).
- **Account lockout** tras 5 fallos (ventana 15 min, desbloqueo automático).
- **Rate limiting** en `/login` (IP + usuario, sliding window).
- **Web**: pantalla de login, gestión de sesión, interceptor 401 → refresh automático.
- **Móvil**: login + `session-store` (SecureStore) con renovación transparente.
- **i18n ES/EN** en todos los textos de usuario (backend `.resx`, frontend `es.json`/`en.json`).
- **Auditoría** de eventos `LoginSuccess`, `LoginFailed`, `RefreshUsed`, `Logout`, `AccountLocked`.
- **OpenAPI** actualizado con ejemplos y códigos de error RFC7807.

## Capabilities

### New Capabilities

- `identity/user-auth`: Autenticación basada en credenciales (email/contraseña) con JWT access+refresh, Argon2id, lockout y rate-limit. Es el único punto de entrada para obtener tokens válidos y derivar el `tenant_id` confiable (claim `tenant_id` en access token). No incluye aprovisionamiento de organizaciones, RBAC, 2FA ni RGPD (specs 003/004).

### Modified Capabilities

- (ninguna: spec 001 no define autenticación)

## Impact

**Backend**: nuevos proyectos/archivos en `Application/Identity` (comandos, handlers, puertos), `Infrastructure/Identity` (Argon2id, JWT, store de refresh tokens, rate limiter), `Api/Endpoints/AuthEndpoints.cs`, configuración en `Setup/IdentitySetup.cs`, recursos i18n `.resx`, migraciones EF (tabla `RefreshToken`, campos en `User`).

**Frontend-web**: `features/auth/` (pantalla login, hook `useAuth`, interceptor axios/fetch, store de sesión), `api-client` regenerado, tests Vitest+RTL.

**Móvil**: `src/screens/login-screen.tsx`, `src/session-store/` (SecureStore + renovación), tests Jest+Detox.

**BD**: migración `AddIdentitySchema` (agnóstica Postgres/SQL Server) con `User`, `RefreshToken`, índices únicos por email+tenant, `PasswordHash`, `LockoutEnd`, `AccessFailedCount`.

**CI**: tests de integración dual-BD para login/refresh/logout/lockout; test de aislamiento tenant (A no ve tokens de B); job i18n paridad ES/EN.

**Despliegue**: claves RSA para firma JWT (generadas en dev, rotadas en prod), variables `Jwt:SigningKey`, `Jwt:Issuer`, `Jwt:Audience`, `Auth:LockoutMaxAttempts`, `Auth:LockoutWindowMinutes`, `Auth:RateLimitLogin`.