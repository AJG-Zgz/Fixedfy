# Delta de especificación: identity/privacy

## ADDED Requirements

### Requirement: Exportación de datos personales (RGPD — acceso)

El sistema SHALL permitir `GET /api/v1/me/export` a cualquier usuario autenticado, devolviendo `200` con `Content-Disposition: attachment; filename=fixedfy-data-YYYYMMDD.json` y un JSON legible por máquina que contenga únicamente datos del propio actor: `profile` (id, email, createdAt, lastLoginAt, isActive), `two-factor` (enabled, recoveryCodesRemaining), `memberships` (rol/estado/fechas), `sessions` (metadatos de refresh tokens sin hashes) y `audit-entries` propias de los últimos 365 días (action, entity, at, ip, user-agent — `ip`/`user-agent` con las columnas nullable de `AuditLogs`: los históricos previos a 004 devuelven `null`, SEC-01/S-02). El endpoint SHALL estar rate-limited a 5/hora por usuario y auditado (`AccountExported`, sin el contenido); SHALL responder `403 PasswordChangeRequired` si el usuario tiene pendiente el primer cambio de contraseña (exención solo del gate de 2FA, ARCH-01/H-03). Su único efecto secundario es el registro de auditoría (semántica GET justificada: autenticación por Bearer neutraliza CSRF; alternativa `POST /me/export` documentada, SEC-01/S-09).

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

El sistema SHALL permitir `DELETE /api/v1/me {password, code?}` (contraseña correcta; y TOTP o código de recuperación si 2FA activado) ejecutando, en una única transacción que cruza las raíces `User` y `Organization` (excepción documentada al patrón H3 de 003, ARCH-01/H-07): revocación de todos los refresh tokens, anonimización en sitio del `User` (email → `deleted-{userId}@anonymized.invalid`, hash de contraseña sustituido por un señuelo aleatorio tipo `DummyHash`, secreto TOTP y códigos eliminados, `IsActive=false`), desactivación de **todas** sus memberships vía la raíz `Organization` (con `DeactivatedAt`) y auditoría `AccountDeleted` (actor = GUID, sin PII). Si el usuario es el último `TenantAdmin` activo de **cualquiera** de sus organizaciones activas, SHALL responder `422 LastActiveAdmin` sin modificar nada. Rate-limit 3/hora.

#### Scenario: Supresión exitosa
- **GIVEN** un usuario no-admin con credenciales correctas
- **WHEN** `DELETE /me`
- **THEN** `204`; en una sola transacción quedan revocadas sus sesiones, anonimizado su perfil y desactivadas todas sus memberships; auditado `AccountDeleted`

#### Scenario: Usuario con 0 o más de una membership
- **GIVEN** un usuario con 0 memberships (caso del seed de 003) o con varias (futuro multi-org)
- **WHEN** `DELETE /me`
- **THEN** funciona en ambos casos: con 0, solo anonimiza el `User`; con varias, todas quedan `Deactivated` (ARCH-01/H-07)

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

El sistema SHALL ejecutar un job de fondo (runner en Infrastructure + adaptador `IHostedService` en Api, registrado siempre, PeriodicTimer ~6 h) que anonimiza —con la misma rutina y auditoría (`RetentionAnonymized`, actor de sistema) que `DELETE /me`— a los usuarios **inactivos con todas sus memberships `Deactivated` desde hace ≥ `Retention:DeactivatedUsers:Days`** (default 90, validación `Days >= 1`), siempre que `Retention:DeactivatedUsers:Enabled=true` (default). El job SHALL ser idempotente, SHALL re-validar dentro de la transacción el estado vigente del candidato (re-lectura de `IsActive` y estado de las memberships con UPDATE condicional verificando filas afectadas: una reactivación en el intervalo descarta al candidato, SEC-01/S-03), SHALL no recibir datos de tenant del exterior, y la única query exenta de filtro global SHALL ser la de `Memberships` con `IgnoreQueryFilters`, con entrada por FQN en la allowlist del escáner, comentario justificativo y test guardián (patrón H1 de 003, ARCH-01/H-10). La migración SHALL aplicar backfill conservador `DeactivatedAt = NOW()` a las memberships `Deactivated` pre-004 (el reloj de retención arranca en el despliegue; nunca borra antes de tiempo, SEC-01/S-04).

#### Scenario: Anonimización por retención
- **GIVEN** un usuario inactivo con todas sus memberships `Deactivated` hace 95 días (`Days=90`)
- **WHEN** corre el job
- **THEN** el usuario queda anonimizado (mismo resultado que `DELETE /me`); auditado `RetentionAnonymized`; el tick sin candidatos NoOp no audita (solo log, ARCH-01/H-14)

#### Scenario: Carrera con reactivación
- **GIVEN** un candidato del job que un admin reactiva entre la selección y el commit
- **WHEN** el job intenta anonimizar
- **THEN** la re-validación en transacción detecta el cambio y el candidato se descarta (test job-vs-reactivación, SEC-01/S-03)

#### Scenario: Usuario desactivado antes del despliegue
- **GIVEN** memberships `Deactivated` con `DeactivatedAt=NULL` (pre-004)
- **WHEN** corre la migración
- **THEN** backfill `DeactivatedAt = NOW()` con test dual-BD (SEC-01/S-04); estos usuarios no expiran antes de los `Days` desde el despliegue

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

**Trazabilidad:**
- Cambio OpenSpec: `openspec/changes/identity-2fa-rgpd/`
- ASVS/MASVS/MASWE: ASVS 5.0.0 **contrastados por CI-01/T14** (fuentes vendidas, mapping CONFIRMADO): retención/supresión de datos V14.2.7 (L3), V14.1.1, V14.2.4 — la exportación RGPD no tiene requisito directo en 5.0.0, cubierta por retención/supresión (`asvs-id-mapping.md` §backend)
- Prueba de aceptación: US-6, US-7, US-8 de `specs/004-identity-2fa-rgpd/spec.md`; T3/T5/T6
