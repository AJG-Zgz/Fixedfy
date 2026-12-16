# user-auth Specification

## Purpose

Define el contrato de autenticación basado en credenciales: login con email/contraseña, JWT access token de 15 minutos firmado RS256, refresh token rotativo de 7 días en cookie httpOnly, hash Argon2id, account lockout tras 5 fallos y rate limiting en el endpoint de login. Esta capacidad es la única fuente de tokens válidos y deriva el `tenant_id` confiable (claim `tenant_id` en el access token) para todo el sistema.

## Requirements

### Requirement: Login con credenciales

El sistema SHALL autenticar usuarios mediante `POST /api/v1/auth/login` con email y contraseña, validando Argon2id y aplicando lockout y rate limiting; cuando el usuario tiene 2FA activado, SHALL responder con un desafío de segundo factor sin emitir tokens, y en caso contrario SHALL mantener el contrato de 002/003 añadiendo el flag `two-factor-required: false`.

#### Scenario: Login sin 2FA mantiene contrato
- **GIVEN** un usuario activo sin 2FA con credenciales válidas
- **WHEN** envía `POST /api/v1/auth/login` correcto
- **THEN** responde `200` con `{access-token, expires-in: 900, password-change-required, two-factor-required: false}` y cookie refresh httpOnly (contrato 002/003 intacto, flag nuevo kebab-case)

#### Scenario: Login con 2FA emite desafío sin tokens
- **GIVEN** un usuario con 2FA activado y credenciales correctas
- **WHEN** login
- **THEN** responde `200` con `{two-factor-required: true, two-factor-token, expires-in: 300}` y **sin** access/refresh token; el token es opaco, de 5 minutos, un solo propósito, ligado al UserId, hash SHA-256 en BD, máx. 1 activo (uno nuevo invalida el anterior); auditado `TwoFactorChallengeIssued` — **nunca** `LoginFailed`

#### Scenario: Errores de credenciales intactos
- **GIVEN** credenciales inválidas, usuario inexistente o cuenta bloqueada
- **WHEN** login
- **THEN** `401 InvalidCredentials` uniforme / `403 AccountLocked` / `429` según 002 (sin cambios)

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

### Requirement: Verificación del segundo factor en login

El sistema SHALL emitir la sesión completa (access 15m + cookie refresh rotativo de 002) mediante `POST /api/v1/auth/2fa/verify {two-factor-token, code}` solo cuando el desafío está activo, no expirado, con menos de 5 fallos, y el `code` es un TOTP válido (RFC 6238, ventana ±1) o un código de recuperación no usado.

#### Scenario: Verificación exitosa
- **GIVEN** un desafío vigente y un código TOTP válido
- **WHEN** `verify`
- **THEN** `200` con sesión completa (mismo cuerpo que login sin 2FA) y cookie refresh; auditado `TwoFactorLoginSuccess` sin PII

#### Scenario: Fallo controlado y lockout del desafío
- **GIVEN** un desafío vigente
- **WHEN** `verify` con código inválido (hasta 5 veces)
- **THEN** las 4 primeras → `400 TwoFactorCodeInvalid` (auditado `TwoFactorFailed`); la 5ª → desafío inutilizable y `403 TwoFactorLocked` (requiere login nuevo)

#### Scenario: Desafío inválido sin oráculo
- **GIVEN** un token usado, expirado, desconocido o de otro usuario
- **WHEN** `verify`
- **THEN** `401 TwoFactorTokenInvalid` (respuesta idéntica en todos los casos, sin filtrar existencias)

#### Scenario: Código de recuperación de un solo uso (consumo atómico)
- **GIVEN** un usuario con 2FA sin dispositivo
- **WHEN** `verify` con un código de recuperación no usado
- **THEN** sesión normal y el código queda consumido con **consumo atómico** (concurrency token en `UsedAt`; dos `verify` paralelos con el mismo código → exactamente **1** sesión); auditado `RecoveryCodeUsed`; reusarlo → `400 TwoFactorCodeInvalid`

#### Scenario: Fuerza bruta limitada
- **GIVEN** más de 10 llamadas a `verify` en 15 minutos desde el mismo usuario+IP (o más de ~100/min desde la misma IP con tokens aleatorios — techo grueso anti-fragmentación de la partición)
- **WHEN** otra petición
- **THEN** `429 Too Many Requests` con `Retry-After`, sin procesar el código; ante challenge inválido (sin usuario identificado) la partición es por **IP + hash del token**, sin oráculo

#### Scenario: Contador de fallos a prueba de carreras
- **GIVEN** dos `verify` paralelos sobre el mismo challenge que fallan
- **WHEN** ambos resuelven
- **THEN** `FailedCount` se incrementa de forma atómica (concurrency token); ningún fallo se pierde por carrera

#### Scenario: Estado vigente re-validado
- **GIVEN** 2FA desactivada (no-admin) o enrolamiento sobrescrito entre el login y el `verify`
- **WHEN** `verify` con el challenge emitido antes
- **THEN** `401 TwoFactorTokenInvalid` (re-validación por BD de `TwoFactorEnabled` y del enrolamiento activo)

#### Scenario: Validación de entrada
- **GIVEN** un cuerpo sin token o sin código (o con formatos inválidos)
- **WHEN** `verify`
- **THEN** `400` ProblemDetails localizado ES/EN con `errors` por campo
