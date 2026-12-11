# user-auth Specification

## Purpose

Define el contrato de autenticación basado en credenciales: login con email/contraseña, JWT access token de 15 minutos firmado RS256, refresh token rotativo de 7 días en cookie httpOnly, hash Argon2id, account lockout tras 5 fallos y rate limiting en el endpoint de login. Esta capacidad es la única fuente de tokens válidos y deriva el `tenant_id` confiable (claim `tenant_id` en el access token) para todo el sistema.

## Requirements

### Requirement: Login con credenciales
El sistema SHALL autenticar usuarios mediante `POST /api/v1/auth/login` con email y contraseña, validando Argon2id y aplicando lockout y rate limiting.

#### Scenario: Login exitoso
- **GIVEN** un usuario activo en el tenant con credenciales válidas
- **WHEN** el cliente envía `POST /api/v1/auth/login` con email y contraseña correctos
- **THEN** responde `200 OK` con `{ accessToken, expiresIn: 900 }` y establece cookie `refreshToken` httpOnly Secure SameSite=Strict (7 días)

#### Scenario: Contraseña incorrecta
- **GIVEN** un usuario existente en el tenant
- **WHEN** el cliente envía contraseña incorrecta
- **THEN** responde `401 Unauthorized` ProblemDetails `code: InvalidCredentials` sin revelar si el email existe; incrementa contador de fallos

#### Scenario: Usuario inexistente
- **GIVEN** un email que no existe en el tenant
- **WHEN** el cliente envía credenciales
- **THEN** responde `401 Unauthorized` ProblemDetails `code: InvalidCredentials` (mismo mensaje que contraseña incorrecta)

#### Scenario: Cuenta bloqueada por lockout
- **GIVEN** un usuario con `AccessFailedCount >= 5` y `LockoutEnd` en el futuro
- **WHEN** el cliente intenta login
- **THEN** responde `403 Forbidden` ProblemDetails `code: AccountLocked` con `retryAfter` en segundos; no valida contraseña

#### Scenario: Rate limit excedido en login
- **GIVEN** más de 10 intentos de login desde la misma IP en 15 minutos (ventana deslizante)
- **WHEN** el cliente envía otra petición de login
- **THEN** responde `429 Too Many Requests` con cabecera `Retry-After`; no procesa credenciales

### Requirement: Refresh token rotativo
El sistema SHALL renovar el access token mediante `POST /api/v1/auth/refresh` consumiendo la cookie `refreshToken`, invalidando la usada y emitiendo una nueva (rotación) con access token fresco.

#### Scenario: Refresh válido
- **GIVEN** una cookie `refreshToken` válida, no revocada y no expirada
- **WHEN** el cliente llama `POST /api/v1/auth/refresh`
- **THEN** responde `200 OK` con nuevo `{ accessToken, expiresIn: 900 }` y rota la cookie `refreshToken` (nueva firma, misma expiración 7 días)

#### Scenario: Refresh token reutilizado (detección de robo)
- **GIVEN** un refresh token que ya fue consumido en un refresh previo
- **WHEN** el cliente intenta usarlo de nuevo
- **THEN** revoca **toda la cadena** de refresh tokens del usuario, responde `401 Unauthorized` `code: TokenReused` y exige login completo

#### Scenario: Refresh token expirado
- **GIVEN** una cookie `refreshToken` cuyo `ExpiresAt` ya pasó
- **WHEN** el cliente llama `POST /api/v1/auth/refresh`
- **THEN** responde `401 Unauthorized` `code: RefreshExpired` y borra la cookie

#### Scenario: Refresh sin cookie
- **GIVEN** una petición sin cookie `refreshToken`
- **WHEN** el cliente llama `POST /api/v1/auth/refresh`
- **THEN** responde `401 Unauthorized` `code: MissingRefreshToken`

### Requirement: Logout y revocación
El sistema SHALL cerrar la sesión mediante `POST /api/v1/auth/logout`, revocando el refresh token actual y opcionalmente todos los del usuario.

#### Scenario: Logout individual
- **GIVEN** una sesión autenticada con refresh token válido
- **WHEN** el cliente llama `POST /api/v1/auth/logout`
- **THEN** responde `204 No Content`, revoca ese refresh token y borra la cookie

#### Scenario: Logout global (opcional, desde web)
- **GIVEN** un usuario autenticado con múltiples dispositivos
- **WHEN** el cliente llama `POST /api/v1/auth/logout?all=true`
- **THEN** revoca **todos** los refresh tokens del usuario y borra la cookie

### Requirement: Derivación del tenant_id confiable
El access token SHALL contener los claims `tenant_id` (GUID de la organización) y `tenant_slug` (slug público), derivados **exclusivamente** de la membership activa del usuario resuelta en base de datos, nunca del cliente.

#### Scenario: Access token incluye tenant_id y tenant_slug correctos
- **GIVEN** un usuario con membership `Active` en la organización X (slug `x`)
- **WHEN** obtiene access token vía login o refresh
- **THEN** el JWT decoded contiene `tenant_id` = X y `tenant_slug` = `x` de la membership en BD

#### Scenario: Membership desactivada entre sesión y refresh
- **GIVEN** un usuario cuya membership pasa a `Deactivated` con access token vivo
- **WHEN** llama `POST /api/v1/auth/refresh`
- **THEN** `403 NoActiveMembership` y no se emite nuevo access token (revalidación por BD en refresh)

### Requirement: Auditoría de eventos de autenticación
Toda mutación relevante SHALL generar `AuditLog{tenant, actor, action, entity, diff, at}` vía pipeline MediatR / interceptor EF.

#### Scenario: Eventos auditados
- **GIVEN** las operaciones de autenticación
- **WHEN** ocurre login exitoso, login fallido, refresh, logout, lockout activado
- **THEN** se persiste `AuditLog` con `action ∈ {LoginSuccess, LoginFailed, TokenRefreshed, Logout, AccountLocked}`, `actor = UserId`, `entity = "User"`, `diff` con metadatos relevantes (IP, user-agent, motivo fallo), sin PII sensible en `diff`

### Requirement: Validación de entrada y errores RFC7807
Los endpoints SHALL validar entrada con FluentValidation y devolver errores RFC7807 consistentes (`400` validación, `401` auth, `403` lockout/tenant, `429` rate limit).

#### Scenario: Body inválido en login
- **GIVEN** petición `POST /api/v1/auth/login` sin email o sin password
- **WHEN** el cliente envía JSON incompleto
- **THEN** responde `400 Bad Request` ProblemDetails con `errors` detallando campos faltantes

#### Scenario: Content-Type no soportado
- **GIVEN** petición con `Content-Type: text/plain`
- **WHEN** el cliente llama cualquier endpoint de auth
- **THEN** responde `415 Unsupported Media Type` ProblemDetails

### Requirement: i18n ES/EN en mensajes de usuario
Todos los textos devueltos al cliente (ProblemDetails `detail`, mensajes de validación) SHALL estar en ES y EN según cabecera `Accept-Language`, con paridad verificada en CI.

#### Scenario: Mensajes en español
- **GIVEN** cabecera `Accept-Language: es`
- **WHEN** ocurre error de credenciales inválidas
- **THEN** `detail` en español ("Credenciales inválidas")

#### Scenario: Mensajes en inglés
- **GIVEN** cabecera `Accept-Language: en`
- **WHEN** ocurre error de credenciales inválidas
- **THEN** `detail` en inglés ("Invalid credentials")

### Requirement: Flag de cambio de contraseña obligatorio en auth
Las respuestas de login y refresh SHALL incluir `password-change-required: boolean` (kebab-case JSON, convención del repo), verdadero cuando la membership del usuario está `Invited` o su `PasswordChangeRequired` es verdadero.

#### Scenario: Login de un invitado
- **GIVEN** un usuario con membership `Invited` y credenciales correctas
- **WHEN** login
- **THEN** `200` con `password-change-required: true` (el bloqueo del resto de endpoints lo fija la spec tenancy-rbac)

#### Scenario: Login de un usuario normal
- **GIVEN** un usuario `Active` con `PasswordChangeRequired=false`
- **WHEN** login
- **THEN** `200` con `password-change-required: false` (cuerpo previo intacto: `access-token`, `expires-in`)

### Requirement: Cambio de contraseña propia
El sistema SHALL permitir `POST /api/v1/me/change-password` con contraseña actual y nueva (política ≥8, mayúscula+minúscula+dígito+símbolo, VO en Domain), validando la actual contra el hash Argon2id, rate-limited a 5/min con partición por usuario **y por IP** (429 con `Retry-After`).

#### Scenario: Cambio exitoso
- **GIVEN** un usuario autenticado con contraseña actual correcta
- **WHEN** envía nueva contraseña válida
- **THEN** `204`; el hash se sustituye; si estaba `PasswordChangeRequired`, membership pasa a `Active` y el flag se limpia; los demás refresh tokens del usuario quedan revocados; auditado como `FirstPasswordChanged` (o cambio ordinario) sin PII

#### Scenario: Contraseña actual incorrecta
- **GIVEN** un usuario autenticado
- **WHEN** envía contraseña actual incorrecta
- **THEN** `401` ProblemDetails localizado; contador de lockout de login NO se incrementa (rate-limit propio del endpoint aplica)

#### Scenario: Nueva contraseña inválida
- **GIVEN** una nueva contraseña que no cumple la política
- **WHEN** se envía
- **THEN** `400` ProblemDetails `code: WeakPassword` con requisitos localizados ES/EN
