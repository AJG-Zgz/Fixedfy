# Delta de especificación: identity/user-auth

## MODIFIED Requirements

### Requirement: Login con credenciales

El sistema SHALL autenticar usuarios mediante `POST /api/v1/auth/login` con email y contraseña, validando Argon2id y aplicando lockout y rate limiting; cuando el usuario tiene 2FA activado, SHALL responder con un desafío de segundo factor sin emitir tokens, y en caso contrario SHALL mantener el contrato de 002/003 añadiendo el flag `two-factor-required: false`.

#### Scenario: Login sin 2FA mantiene contrato
- **GIVEN** un usuario activo sin 2FA con credenciales válidas
- **WHEN** envía `POST /api/v1/auth/login` correcto
- **THEN** responde `200` con `{access-token, expires-in: 900, password-change-required, two-factor-required: false}` y cookie refresh httpOnly (contrato 002/003 intacto, flag nuevo kebab-case)

#### Scenario: Login con 2FA emite desafío sin tokens
- **GIVEN** un usuario con 2FA activado y credenciales correctas
- **WHEN** login
- **THEN** responde `200` con `{two-factor-required: true, two-factor-token, expires-in: 300}` y **sin** access/refresh token; el token es opaco, de 5 minutos, un solo propósito, ligado al UserId, hash SHA-256 en BD, máx. 1 activo (uno nuevo invalida el anterior); auditado `TwoFactorChallengeIssued` — **nunca** `LoginFailed` (ARCH-01/H-05)

#### Scenario: Errores de credenciales intactos
- **GIVEN** credenciales inválidas, usuario inexistente o cuenta bloqueada
- **WHEN** login
- **THEN** `401 InvalidCredentials` uniforme / `403 AccountLocked` / `429` según 002 (sin cambios)

## ADDED Requirements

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
- **THEN** sesión normal y el código queda consumido con **consumo atómico** (`UPDATE … WHERE UsedAt IS NULL` verificando filas afectadas o concurrency token; dos `verify` paralelos con el mismo código → exactamente **1** sesión, SEC-01/S-05); auditado `RecoveryCodeUsed`; reusarlo → `400 TwoFactorCodeInvalid`

#### Scenario: Fuerza bruta limitada
- **GIVEN** más de 10 llamadas a `verify` en 15 minutos desde el mismo usuario+IP (o más de ~100/min desde la misma IP con tokens aleatorios — techo grueso anti-fragmentación de la partición, SEC-01/S-08)
- **WHEN** otra petición
- **THEN** `429 Too Many Requests` con `Retry-After`, sin procesar el código; ante challenge inválido (sin usuario identificado) la partición es por **IP + hash del token**, sin oráculo (ARCH-01/H-06)

#### Scenario: Contador de fallos a prueba de carreras
- **GIVEN** dos `verify` paralelos sobre el mismo challenge que fallan
- **WHEN** ambos resuelven
- **THEN** `FailedCount` se incrementa de forma atómica (columna de versión o incremento en BD); ningún fallo se pierde por carrera (ARCH-01/H-06)

#### Scenario: Estado vigente re-validado
- **GIVEN** 2FA desactivada (no-admin) o enrolamiento sobrescrito entre el login y el `verify`
- **WHEN** `verify` con el challenge emitido antes
- **THEN** `401 TwoFactorTokenInvalid` (re-validación por BD de `TwoFactorEnabled` y del enrolamiento activo, SEC-01/S-11)

#### Scenario: Validación de entrada
- **GIVEN** un cuerpo sin token o sin código (o con formatos inválidos)
- **WHEN** `verify`
- **THEN** `400` ProblemDetails localizado ES/EN con `errors` por campo

**Trazabilidad:**
- Cambio OpenSpec: `openspec/changes/identity-2fa-rgpd/`
- ASVS/MASVS/MASWE: ASVS 5.0.0 **contrastados por CI-01/T14** (fuentes vendidas, mapping CONFIRMADO): anti-fuerza bruta V6.6.3, V2.4.1, V6.3.1 · sesión/token de un solo uso V7.2.3, V7.2.2, V7.1.2 (`asvs-id-mapping.md` §backend)
- Prueba de aceptación: US-2 de `specs/004-identity-2fa-rgpd/spec.md`; T6 batería negativa
