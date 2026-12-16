# Delta de especificación: identity/two-factor

## ADDED Requirements

### Requirement: Enrolamiento y activación de 2FA TOTP

El sistema SHALL permitir `POST /api/v1/me/2fa/setup` (genera secreto Base32 de 160 bits, lo persiste cifrado AES-256-GCM en estado pendiente y devuelve `{secret, otpauth-uri}` una sola vez) y `POST /api/v1/me/2fa/activate {code}` (valida el TOTP, habilita 2FA y devuelve 10 códigos de recuperación en claro una sola vez, persistidos solo como hash).

#### Scenario: Setup exitoso
- **GIVEN** un usuario autenticado sin 2FA activado
- **WHEN** `POST /api/v1/me/2fa/setup`
- **THEN** `200 {secret, otpauth-uri}` con URI `otpauth://totp/Fixedfy:{email}?secret=…&issuer=Fixedfy&algorithm=SHA1&digits=6&period=30`; el secreto no vuelve a entregarse ni aparece en logs/auditoría

#### Scenario: Activación exitosa
- **GIVEN** un enrolamiento pendiente
- **WHEN** `activate {code}` con TOTP válido
- **THEN** `200 {recovery-codes: [10]}`; `TwoFactorEnabled=true`; auditado `TwoFactorActivated`; los códigos se muestran una sola vez

#### Scenario: Errores de enrolamiento
- **GIVEN** código inválido, enrolamiento inexistente o 2FA ya activado
- **WHEN** `activate` / `setup`
- **THEN** `400 TwoFactorCodeInvalid` / `409 TwoFactorNotPending` / `409 TwoFactorAlreadyEnabled` respectivamente; rate-limit `activate` 10/15min usuario+IP y `setup` 5/h

#### Scenario: Secreto protegido en reposo
- **GIVEN** el secreto persistido
- **WHEN** se inspecciona la BD
- **THEN** solo existe la cifra AES-256-GCM (tag de 16 bytes explícito, nonce de 12 bytes por operación); sin clave por defecto (el arranque falla si falta `Identity:TwoFactor:EncryptionKey`); la clave de MAC de recovery codes se **deriva por HKDF** de la clave maestra (etiquetas `totp-encryption`/`recovery-mac`, ARCH-01/H-01/H-02)

### Requirement: Códigos de recuperación y desactivación

El sistema SHALL permitir `POST /api/v1/me/2fa/recovery-codes/regenerate {code}` (nuevo bloque de 10, los anteriores inválidos) y `POST /api/v1/me/2fa/disable {password, code}` para usuarios con 2FA opcional, y SHALL rechazar la desactivación de un `TenantAdmin` activo (`409 TwoFactorMandatory`).

#### Scenario: Regeneración
- **GIVEN** un usuario con 2FA activado
- **WHEN** `regenerate {code}` con TOTP válido
- **THEN** `200 {recovery-codes}` nuevos; los anteriores inválidos; auditado `RecoveryCodesRegenerated`; rate-limit 5/h

#### Scenario: Desactivación permitida (no admin)
- **GIVEN** un Agent/Reporter con 2FA
- **WHEN** `disable {password, code}` con contraseña y TOTP (o recovery) válidos
- **THEN** `204`; secreto, códigos y desafíos eliminados; auditado `TwoFactorDisabled`; rate-limit 5/h

#### Scenario: Desactivación prohibida para admin
- **GIVEN** un `TenantAdmin` activo con 2FA
- **WHEN** `disable` con credenciales correctas
- **THEN** `409 TwoFactorMandatory` (regla en Domain; no se desactiva)

#### Scenario: Credenciales de desactivación incorrectas
- **GIVEN** contraseña o código incorrectos
- **WHEN** `disable`
- **THEN** `401 InvalidCredentials` / `400 TwoFactorCodeInvalid` sin desactivar

### Requirement: 2FA obligatorio para TenantAdmin (gate)

El sistema SHALL responder `403 TwoFactorRequired` (ProblemDetails ES/EN) en todo endpoint autenticado no exento cuando la membership activa resuelta por BD es `TenantAdmin` con organización activa y el usuario no tiene 2FA habilitado; la resolución SHALL ser por petición desde BD (cortes inmediatos), con prioridad entre `PasswordChangeRequired` y `NoActiveMembership`, metadata de exención **separada** (`SkipTwoFactorGateMetadata`) y esta matriz por endpoint: `/me/2fa/*` exenta solo del gate de 2FA; `/auth/refresh` y `/auth/logout` exentas de ambos gates; **`/me/change-password` exenta de ambos gates** (cambiar contraseña precede al enrolamiento — evita el *deadlock* del admin con ambos flags, SEC-01/S-01); `/me/export` y `DELETE /me` exentas **solo** del gate de 2FA (con `PasswordChangeRequired=true` responden `403 PasswordChangeRequired`, con test).

#### Scenario: Admin sin 2FA no puede operar
- **GIVEN** un `TenantAdmin` activo sin 2FA, con sesión emitida
- **WHEN** llama `GET /api/v1/users`
- **THEN** `403 TwoFactorRequired`; los datos de otros no se exponen

#### Scenario: Allowlist permite activar
- **GIVEN** el mismo admin
- **WHEN** llama un endpoint de la matriz de exenciones
- **THEN** opera con normalidad (salvo el caso password-pendiente definido arriba, ARCH-01/H-03)

#### Scenario: Resolución por BD e inmediata
- **GIVEN** el admin activa 2FA y luego lo intenta desactivar por cualquier vía
- **WHEN** llama un endpoint protegido tras cada cambio
- **THEN** `200` tras activar y de nuevo `403 TwoFactorRequired` si quedara deshabilitado (sin esperar expiración del token)

#### Scenario: 2FA opcional para no admins
- **GIVEN** un Agent/Reporter sin 2FA
- **WHEN** opera normalmente
- **THEN** sin bloqueo

#### Scenario: Precedencia de gates sin deadlock
- **GIVEN** un admin invitado con `PasswordChangeRequired=true` y sin 2FA
- **WHEN** `POST /me/change-password` y luego `POST /me/2fa/setup`
- **THEN** ambas responden `200` en secuencia (`change-password` exenta de ambos gates, SEC-01/S-01); el gate de contraseña se levanta con el cambio y el de 2FA con la activación; test del flujo completo exigido

#### Scenario: Flag de configuración
- **GIVEN** `Identity:TwoFactor:EnforceForTenantAdmin=false` (p. ej. Development)
- **WHEN** un admin sin 2FA opera
- **THEN** sin bloqueo (comportamiento verificado en tests con el flag activo por defecto)

#### Scenario: Autorización revocada con token vivo
- **GIVEN** un admin cuya membership se desactiva con access token vivo
- **WHEN** llama un endpoint
- **THEN** `403` (snapshot por BD de 003 intacto; el gate no retiene privilegios del token)

### Requirement: Auditoría y privacidad de la 2FA

Toda operación de 2FA SHALL quedar auditada (`TwoFactorSetup`, `TwoFactorActivated`, `TwoFactorDisabled`, `TwoFactorLoginSuccess`, `TwoFactorFailed`, `RecoveryCodesRegenerated`, `RecoveryCodeUsed`) con diff solo de metadatos; secretos TOTP, códigos de recuperación y tokens de desafío SHALL aparecer jamás en logs, diffs ni respuestas sucesivas.

#### Scenario: Sin secretos en evidencias
- **GIVEN** cualquier operación de 2FA
- **WHEN** se inspeccionan logs y AuditLog
- **THEN** no contiene `secret`, `otpauth`, códigos ni tokens; diff solo con acción/actor/entidad/fecha

#### Scenario: Mensajes ES/EN
- **GIVEN** `Accept-Language: es|en`
- **WHEN** cualquier error de 2FA
- **THEN** `detail` localizado con paridad de recursos verificada en CI

**Trazabilidad:**
- Cambio OpenSpec: `openspec/changes/identity-2fa-rgpd/`
- ASVS/MASVS/MASWE: ASVS 5.0.0 **contrastados por CI-01/T14** (fuentes vendidas, mapping CONFIRMADO): 2º factor TOTP V6.3.3, V6.5.1, V6.5.3, V6.5.5 · secreto/cifrado en reposo V11.3.2, V11.3.3, V11.3.4, V11.1.1 · anti-fuerza bruta V6.6.3, V2.4.1, V6.3.1 (`asvs-id-mapping.md` §backend)
- Prueba de aceptación: US-1, US-3, US-4, US-5 de `specs/004-identity-2fa-rgpd/spec.md`; T1/T3/T5/T6
