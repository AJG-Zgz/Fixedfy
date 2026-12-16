# privacy Specification

## Purpose

Define los derechos RGPD del titular en Fixedfy: exportación de datos personales en formato máquina, supresión de la cuenta mediante anonimización transaccional irreversible que preserva la trazabilidad de auditoría, y retención configurable de los datos de usuarios desactivados con job de fondo idempotente.

## Requirements

### Requirement: Exportación de datos personales (RGPD — acceso)

El sistema SHALL permitir `GET /api/v1/me/export` a cualquier usuario autenticado, devolviendo `200` con `Content-Disposition: attachment; filename=fixedfy-data-YYYYMMDD.json` y un JSON legible por máquina que contenga únicamente datos del propio actor: `profile` (id, email, createdAt, lastLoginAt, isActive), `two-factor` (enabled, recoveryCodesRemaining), `memberships` (rol/estado/fechas), `sessions` (metadatos de refresh tokens sin hashes) y `audit-entries` propias de los últimos 365 días (action, entity, at, ip, user-agent — los históricos previos a la introducción de las columnas devuelven `null`). El endpoint SHALL estar rate-limited a 5/hora por usuario y auditado (`AccountExported`, sin el contenido); SHALL responder `403 PasswordChangeRequired` si el usuario tiene pendiente el primer cambio de contraseña (exención solo del gate de 2FA). Su único efecto secundario es el registro de auditoría (semántica GET justificada: autenticación por Bearer neutraliza CSRF).

#### Scenario: Export exitoso
- **GIVEN** un usuario autenticado (cualquier rol)
- **WHEN** `GET /me/export`
- **THEN** `200` con JSON adjunto que incluye sus datos y jamás secretos (TOTP, hashes, tokens) ni datos personales de terceros

#### Scenario: Auto-contención
- **GIVEN** usuarios de las organizaciones A y B
- **WHEN** el usuario de A exporta
- **THEN** el JSON no contiene datos de usuarios de B ni de organizaciones ajenas (test de auto-contención, dual-BD)

#### Scenario: Rate limit y auditoría
- **GIVEN** más de 5 exportaciones en 1 hora del mismo usuario
- **WHEN** otra petición
- **THEN** `429` con `Retry-After`; auditado `AccountExported` (sin el contenido); sin PII en logs

### Requirement: Supresión de la cuenta (RGPD — olvido)

El sistema SHALL permitir `DELETE /api/v1/me {password, code?}` (contraseña correcta; y TOTP o código de recuperación si 2FA activado) ejecutando, en una única transacción que cruza las raíces `User` y `Organization`: revocación de todos los refresh tokens, anonimización en sitio del `User` (email → `deleted-{userId}@anonymized.invalid`, hash de contraseña sustituido por un señuelo aleatorio, secreto TOTP y códigos eliminados, `IsActive=false`), desactivación de **todas** sus memberships vía la raíz `Organization` (con `DeactivatedAt`) y auditoría `AccountDeleted` (actor = GUID, sin PII). Si el usuario es el último `TenantAdmin` activo de **cualquiera** de sus organizaciones activas, SHALL responder `422 LastActiveAdmin` sin modificar nada. Rate-limit 3/hora.

#### Scenario: Supresión exitosa
- **GIVEN** un usuario no-admin con credenciales correctas
- **WHEN** `DELETE /me`
- **THEN** `204`; en una sola transacción quedan revocadas sus sesiones, anonimizado su perfil y desactivadas todas sus memberships; auditado `AccountDeleted`

#### Scenario: Usuario con 0 o más de una membership
- **GIVEN** un usuario con 0 memberships o con varias (futuro multi-org)
- **WHEN** `DELETE /me`
- **THEN** funciona en ambos casos: con 0, solo anonimiza el `User`; con varias, todas quedan `Deactivated`

#### Scenario: Último admin protegido
- **GIVEN** el único `TenantAdmin` activo de su organización
- **WHEN** `DELETE /me`
- **THEN** `422 LastActiveAdmin` y ningún cambio persistido

#### Scenario: Confirmación obligatoria
- **GIVEN** contraseña incorrecta (o código 2FA inválido)
- **WHEN** `DELETE /me`
- **THEN** `401 InvalidCredentials` / `400 TwoFactorCodeInvalid` sin modificar nada

#### Scenario: Cuenta anonimizada no autentica
- **GIVEN** un usuario ya anonimizado
- **WHEN** intenta login con su email anterior (o el placeholder)
- **THEN** `401 InvalidCredentials` (cuenta inactiva y sin credencial)

#### Scenario: Trazabilidad preservada sin PII
- **GIVEN** los AuditLog del usuario borrado
- **WHEN** se consultan
- **THEN** se conservan con el GUID del actor y sin el email en claro; `GET /users` de su organización muestra la membership desactivada con email placeholder (sin filtrado retroactivo)

#### Scenario: Self-service estricto
- **GIVEN** cualquier intento de operar sobre otro usuario
- **WHEN** se inspecciona el contrato
- **THEN** no existe parámetro de usuario en los endpoints `me/*`; el UserId SIEMPRE se deriva del token

### Requirement: Retención configurable de datos de usuarios desactivados

El sistema SHALL ejecutar un job de fondo (runner en Infrastructure + adaptador `IHostedService` en Api, registrado siempre, PeriodicTimer ~6 h) que anonimiza —con la misma rutina y auditoría (`RetentionAnonymized`, actor de sistema) que `DELETE /me`— a los usuarios **inactivos con todas sus memberships `Deactivated` desde hace ≥ `Retention:DeactivatedUsers:Days`** (default 90, validación `Days >= 1`), siempre que `Retention:DeactivatedUsers:Enabled=true` (default). El job SHALL ser idempotente, SHALL re-validar dentro de la transacción el estado vigente del candidato (re-lectura de `IsActive` y estado de las memberships: una reactivación en el intervalo descarta al candidato), SHALL no recibir datos de tenant del exterior, y la única query exenta de filtro global SHALL ser la de `Memberships` con `IgnoreQueryFilters`, con entrada por FQN en la allowlist del escáner, comentario justificativo y test guardián. La migración SHALL aplicar backfill conservador `DeactivatedAt = NOW()` a las memberships `Deactivated` previas (el reloj de retención arranca en el despliegue; nunca borra antes de tiempo). La anonimización SHALL eliminar también las filas hijas de 2FA del candidato (códigos de recuperación y desafíos).

#### Scenario: Anonimización por retención
- **GIVEN** un usuario inactivo con todas sus memberships `Deactivated` hace 95 días (`Days=90`)
- **WHEN** corre el job
- **THEN** el usuario queda anonimizado (mismo resultado que `DELETE /me`); auditado `RetentionAnonymized`; el tick sin candidatos NoOp no audita (solo log)

#### Scenario: Carrera con reactivación
- **GIVEN** un candidato del job que un admin reactiva entre la selección y el commit
- **WHEN** el job intenta anonimizar
- **THEN** la re-validación en transacción detecta el cambio y el candidato se descarta (test job-vs-reactivación)

#### Scenario: Usuario desactivado antes del despliegue
- **GIVEN** memberships `Deactivated` con `DeactivatedAt=NULL` (pre-migración)
- **WHEN** corre la migración
- **THEN** backfill `DeactivatedAt = NOW()` con test dual-BD; estos usuarios no expiran antes de los `Days` desde el despliegue

#### Scenario: Umbral estricto e idempotencia
- **GIVEN** un usuario desactivado hace 89 días, y otro ya anonimizado
- **WHEN** corre el job
- **THEN** el primero no se procesa (umbral `>=` no alcanzado) y el segundo no se re-procesa

#### Scenario: Flag deshabilitado
- **GIVEN** `Enabled=false`
- **WHEN** corre el job
- **THEN** NoOp observable en logs, sin errores ni cambios

#### Scenario: Configuración inválida
- **GIVEN** `Days=0` o negativo
- **WHEN** arranca la aplicación
- **THEN** fallo explícito de validación de configuración (fail-fast)
