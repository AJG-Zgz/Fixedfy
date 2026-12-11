# Delta de especificación: identity / user-auth (MODIFIED)

> Base: `openspec/specs/identity/user-auth/spec.md` (002). Este delta añade la derivación del tenant desde `Membership`, el claim `tenant_slug`, el flag `passwordChangeRequired` y el endpoint de cambio de contraseña propio. Los requirements de login/refresh/logout de 002 permanecen vigentes salvo lo modificado aquí.

## MODIFIED Requirements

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

## ADDED Requirements

### Requirement: Flag de cambio de contraseña obligatorio en auth

Las respuestas de login y refresh SHALL incluir `password-change-required: boolean` (kebab-case JSON, convención del repo), verdadero cuando la membership del usuario está `Invited` o su `PasswordChangeRequired` es verdadero.

#### Scenario: Login de un invitado
- **GIVEN** un usuario con membership `Invited` y credenciales correctas
- **WHEN** login
- **THEN** `200` con `password-change-required: true` (el bloqueo del resto de endpoints lo fija el delta tenancy-rbac)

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

**Trazabilidad:**
- Cambio OpenSpec: `openspec/changes/identity-tenancy-rbac/`
- ASVS: **V4 Authentication, V6 Session** (numeración 5.0.0; la cita «V6/V7» original usaba capítulos de 4.0); números de requisito exactos por contrastar en AUD-01
- Prueba de aceptación: `specs/003-identity-tenancy-rbac/spec.md` §11
