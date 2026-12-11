# tenancy-rbac Specification

## Purpose

Define el modelo de pertenencia multi-tenant con datos reales: aprovisionamiento self-service de organizaciones con `TenantAdmin` fundador, `Membership` como única autoridad de pertenencia y rol (reemplazando a `User.TenantId`), autorización por políticas de permiso resueltas en base de datos por petición, gestión de usuarios limitada a la organización del token, y el primer cambio de contraseña obligatorio con auditoría de las mutaciones de tenancy.

## Requirements

### Requirement: Aprovisionamiento self-service de organizaciones

El sistema SHALL permitir crear una organización y su usuario fundador `TenantAdmin` mediante `POST /api/v1/organizations` (anónimo, rate-limited 5/60min/IP con los `409` contando para la cuota), de forma transaccional e idempotente solo por validación.

#### Scenario: Provisioning exitoso
- **GIVEN** un visitante anónimo
- **WHEN** envía `{organizationName, slug, adminEmail, adminPassword}` válidos con slug no ocupado
- **THEN** responde `201 Created` con `{ id, name, slug, createdAt }` (sin cabecera `Location`: la ruta GET no existe en MVP); existen `Organization` activa, `User` activo y `Membership(Active, TenantAdmin)`; el fundador puede login de inmediato

#### Scenario: Slug ocupado o en carrera
- **GIVEN** el slug `acme` ya registrado (o dos provisiones concurrentes con el mismo slug)
- **WHEN** se envía otro provisioning con `slug: "acme"`
- **THEN** responde `409` ProblemDetails `code: SlugTaken` (precomprobación o constraint único como árbitro; nunca `500`), sin datos de la otra organización y consume cuota del rate-limit

#### Scenario: Abuso del endpoint
- **GIVEN** más de 5 provisiones (éxito o 409) desde la misma IP en 60 minutos
- **WHEN** llega otra petición
- **THEN** responde `429` con `Retry-After` y no procesa el cuerpo

### Requirement: Membership como única autoridad de pertenencia

El sistema SHALL modelar la pertenencia como `Membership{OrganizationId, UserId, Role, Status, PasswordChangeRequired}` hija de la raíz `Organization`, única por usuario, y SHALL retirar `User.TenantId` como fuente de tenant.

#### Scenario: Login deriva el tenant de la membership
- **GIVEN** un usuario con membership `Active` en la organización X
- **WHEN** login correcto
- **THEN** el JWT contiene `tenant_id` = X y `tenant_slug` = slug de X resueltos de BD, nunca del cliente

#### Scenario: Usuario sin membership activa
- **GIVEN** un usuario cuya única membership está `Deactivated`
- **WHEN** intenta login
- **THEN** `403 NoActiveMembership` (contrato 002 intacto)

### Requirement: Autorización por políticas de permiso resueltas por BD

El sistema SHALL autorizar cada endpoint con políticas de permiso (`User:List`, `User:Invite`, `User:Manage`, `Tenant:Configure`, `Incident:*`, `Report:View`) resueltas por petición contra la membership activa en BD, con negación por defecto; nunca SHALL autorizar por claims de rol del token ni por strings de rol.

#### Scenario: Permiso insuficiente
- **GIVEN** un `Agent` autenticado
- **WHEN** llama `POST /api/v1/users`
- **THEN** `403` ProblemDetails `code: Forbidden` sin filtrar existencias

#### Scenario: Privilegio revocado con token vivo
- **GIVEN** un usuario desactivado o degradado de rol con access token aún no expirado
- **WHEN** llama un endpoint protegido
- **THEN** `403` (la resolución por BD no retiene privilegios del token)

### Requirement: Gestión de usuarios por el TenantAdmin

El sistema SHALL ofrecer `GET|POST|PATCH /api/v1/users` limitados a la organización del token, con invitación (contraseña temporal, `Status=Invited`, `PasswordChangeRequired=true`), activación/desactivación y cambio de rol, auditando cada mutación. `PATCH` SHALL exigir al menos un campo (`status` y/o `role`), aplicarlos atómicamente en una única mutación auditada, permitir `ChangeRole` sobre `Invited` y evaluar el invariante de último admin sobre la combinación resultante. La desactivación efectiva de un miembro SHALL revocar sus refresh tokens en la misma transacción (endurecimiento AUD-02, más estricto que la revalidación-en-uso).

#### Scenario: Lista propia paginada
- **GIVEN** un `TenantAdmin`
- **WHEN** llama `GET /api/v1/users?page=&pageSize=`
- **THEN** `200` con usuarios de su organización y `X-Total-Count`; `pageSize` se clampea a un techo de 100; ids o filtros de otra organización no producen filas

#### Scenario: Invitación
- **GIVEN** un `TenantAdmin` y una contraseña inicial que cumple la política (≥8, mayúscula+minúscula+dígito+símbolo)
- **WHEN** `POST /api/v1/users {email, role, initialPassword}`
- **THEN** `201` + `Location`; membership `Invited` con `PasswordChangeRequired=true`; el invitado puede login solo para cambiar contraseña

#### Scenario: Email global no disponible
- **GIVEN** el email ya pertenece a un usuario de **otra** organización (índice único global de email/UserId)
- **WHEN** `POST /api/v1/users` con ese email
- **THEN** `409` ProblemDetails `code: EmailNotAvailable` — mismo código que para "ya miembro de esta organización", sin distinguir causa ni revelar la otra organización; el índice único es el árbitro final ante carreras (nunca `500`)

#### Scenario: Cross-tenant en mutación
- **GIVEN** organizaciones A y B con datos reales
- **WHEN** el admin de A lista o parcha un id de B
- **THEN** lista vacía de B y `404` en mutaciones; ninguna fila de B accesible desde A (dual-BD)

#### Scenario: Autogestión bloqueada
- **GIVEN** un `TenantAdmin`
- **WHEN** `PATCH` sobre su propio id (estado o rol)
- **THEN** `409 SelfManagement`

#### Scenario: Último admin protegido
- **GIVEN** la organización con un único `TenantAdmin` activo
- **WHEN** se desactiva o degrada a ese usuario
- **THEN** `422 LastActiveAdmin` y la mutación no persiste (el invariante se evalúa sobre la combinación resultante en Domain/Application; con actor HTTP legítimo la autodesactivación cae antes en `409 SelfManagement`)

#### Scenario: Desactivación revoca la sesión del miembro
- **GIVEN** un miembro `Active` con refresh token en curso
- **WHEN** el admin lo desactiva
- **THEN** sus refresh tokens quedan revocados en la misma transacción (`401 TokenReused` al intentar refresh, incluso si luego es reactivado); el reingreso exige login nuevo

### Requirement: Primer cambio de contraseña obligatorio

El sistema SHALL bloquear todo endpoint autenticado (salvo `POST /api/v1/me/change-password`, `auth/refresh`, `auth/logout`) con `403 PasswordChangeRequired` mientras `PasswordChangeRequired=true`, y al completar el cambio SHALL marcar `Active`, revocar los demás refresh tokens y auditar.

#### Scenario: Bloqueo hasta el cambio
- **GIVEN** un usuario `Invited` con login correcto
- **WHEN** llama cualquier endpoint distinto de la allowlist
- **THEN** `403 PasswordChangeRequired`; login y refresh responden con `password-change-required: true` (kebab-case JSON)

#### Scenario: Cambio completado
- **GIVEN** el mismo usuario
- **WHEN** `POST /api/v1/me/change-password` con contraseña actual correcta y nueva válida
- **THEN** `204`; `PasswordChangeRequired=false`; los demás refresh tokens quedan revocados; auditado como `FirstPasswordChanged` sin PII

### Requirement: Auditoría de mutaciones de tenancy

El sistema SHALL persistir `AuditLog{tenant, actor, action, entity, diff, at}` para `OrganizationProvisioned, MemberInvited, MemberActivated, MemberDeactivated, MemberRoleChanged, FirstPasswordChanged`, con `diff` solo de metadatos (sin contraseñas, hashes ni PII) y truncado a 2048; el propio log de auditoría SHALL estar sujeto al aislamiento por tenant en lectura (filtro global; cualquier lector futuro hereda la protección) — nota: la columna usa `TenantId`, protegida por filtro explícito de entidad.

#### Scenario: Auditoría de invitación
- **GIVEN** una invitación exitosa
- **WHEN** se consulta el audit
- **THEN** existe entrada con `action=MemberInvited`, actor=admin, entity="Membership" y diff con solo metadatos (ip, user-agent, rol asignado); el email del invitado NO aparece en el diff (ni en claro ni hasheado)

#### Scenario: Aislamiento del log de auditoría
- **GIVEN** registros de auditoría de las organizaciones A y B
- **WHEN** un lector resuelve el contexto del tenant A
- **THEN** solo obtiene filas de A; sin contexto de tenant resuelto, la lectura no devuelve filas (fail-closed, huérfanos jamás visibles)
