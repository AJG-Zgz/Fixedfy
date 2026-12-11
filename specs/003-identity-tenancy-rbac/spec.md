# Spec 003: Identity & Tenancy — Organizaciones, Membership y RBAC por políticas

> **Estado**: APROBADA (2026-12-10)
> **Rama**: `feat/specs-003-identity-tenancy-rbac` · PR con `Closes specs/003`
> **Referencia**: `docs/roadmap-mvp.md` Fase 1. Depende de: 001 (plataforma), 002 (identity-auth).
> **Áreas**: backend (dominio/Application/Infrastructure/Api) + frontend-web (gestión de usuarios Admin). Móvil: sin cambios funcionales (login de 002 ya consume los claims; se documenta en §9).

## 1. Contexto

- **Bounded context**: `Identity & Tenancy`.
- **Problema / motivación**: tras 002 existen `User` con `TenantId` provisional (sin tabla), guard `X-Tenant-Slug` que compara claim-vs-cabecera (el claim `tenant_slug` aún no se emite), convención de filtro global EF verificada con entidades de prueba, y auditoría limitada a comandos de auth. No existe el modelo real de organizaciones: ni `Organization`, ni `Membership`, ni roles como autoridad de permisos. Sin esto no hay aislamiento verificable A-no-ve-B ni gestión de usuarios.
- **Decisiones aprobadas (2026-12-10)**:
  - **D1 — Provisioning self-service**: `POST /api/v1/organizations` es público (anónimo), con rate-limit y validación estricta; crea organización + usuario `TenantAdmin` fundador activo.
  - **D2 — Invitación con contraseña temporal**: el Admin fija la contraseña inicial; el usuario queda `Invited` con `PasswordChangeRequired=true` y debe cambiarla en el primer login antes de operar. Sin dependencia del email (llega en 009).
  - **D3 — Alcance de interfaz**: backend + pantalla web de gestión de usuarios (solo `TenantAdmin`). Móvil sin cambios funcionales.
  - **D4 — Membership como fuente del tenant**: `User.TenantId` se retira; el tenant activo y el rol viven en `Membership{UserId, OrganizationId, Role, Status}`. Un usuario pertenece a **una sola** organización en MVP.
- **Fuera de alcance**: 2FA y RGPD (004), invitaciones por email / push (009), planes y cuotas de billing (014; `IQuotaGuard` queda en NoOp), SSO, organizaciones múltiples por usuario, reset de contraseña por Admin, catálogos de ticketing (005).

## 2. Actores y permisos (matriz RBAC)

Los roles (`TenantAdmin`, `Agent`, `Reporter`) son **asignaciones en `Membership`**; la autorización es siempre por **política de permiso** (`[Authorize(Policy="...")]`), nunca por comparación de string de rol en el handler. El permiso se resuelve **por petición desde BD** (rol + estado de la membership activa), no desde claims del token: desactivar a un usuario o cambiar su rol corta el acceso de inmediato, sin esperar a que expire el access token de 15 min.

| Permiso (política) | TenantAdmin | Agent | Reporter | Endpoints que lo exigen (en esta spec) |
|---|---|---|---|---|
| `User:List` | ✅ | — | — | `GET /api/v1/users` |
| `User:Invite` | ✅ | — | — | `POST /api/v1/users` |
| `User:Manage` (activar/desactivar/rol) | ✅ | — | — | `PATCH /api/v1/users/{id}` |
| `Tenant:Configure` | ✅ | — | — | (reservado, efectivo en 005+) |
| `Incident:Create` / `Incident:Assign` / `Incident:Transition` / `Incident:Comment` / `Incident:CommentInternal` / `Incident:View` | ✅ | ✅ (CommentInternal sí; Create/View sí; Assign/Transition sí) | ✅ (Create/View/Comment) | (catálogo definido aquí; aplicación efectiva en 005+) |
| `Report:View` | ✅ | ✅ | — | (efectivo en 011+) |

Reglas transversales:

- Endpoints de gestión de usuarios (`/users*`) exigen además pertenencia activa a la organización del `tenant_id` del token (deriva de `Membership`, §3).
- Ningún actor puede autogerir su propio rol/estado (`PATCH` sobre sí mismo → `409`), ni un `TenantAdmin` puede dejar a su organización **sin ningún `TenantAdmin` activo** (último admin → `422`).

## 3. Modelo de dominio

- **Raíces**: `Organization` (nueva), `User` (existente, se retira `TenantId`). `Membership` es entidad hija **solo vía raíz `Organization`**.
- **`Organization`**: `Id`, `Name` (1–120), `Slug` (VO inmutable), `IsActive`, `CreatedAt`. Comportamiento: `AddMembership(userId, role)`, `ChangeRole(membershipId, role)`, `SetStatus(membershipId, active|inactive)`. Invariantes: slug único global, al menos un membership activo con rol `TenantAdmin` (cuando la organización está activa).
- **`Slug` VO**: minúsculas `[a-z0-9]`, guiones internos permitidos, 3–50 caracteres (`^[a-z0-9](?:[a-z0-9-]{1,48}[a-z0-9])$`); sin normalizaciones creativas: se valida y se rechaza lo que no cumpla (`400`).
- **`Membership`**: `Id`, `OrganizationId`, `UserId` (único global en MVP), `Role` (`TenantAdmin | Agent | Reporter`), `Status` (`Invited | Active | Deactivated`), `PasswordChangeRequired` (bool), `CreatedAt`, `ActivatedAt`. Un usuario sin membership activa no puede login (`403 NoActiveMembership`, ya definido en 002).
- **`User`**: se elimina `TenantId` y `SetTenantId`; el login/refresh resuelven el tenant vía `IMembershipResolver` → membership activa (`Active`, o `Invited` para el flujo de primer cambio de contraseña).
- **Eventos de dominio**: `OrganizationProvisioned`, `MemberInvited`, `MemberActivated`, `MemberDeactivated`, `MemberRoleChanged`, `FirstPasswordChanged`.
- **Prohibiciones**: Ticketing (y cualquier otro contexto) jamás referencia `Membership` directamente; el acceso es por `ITenantContext` + filtro global. `DbContext` sigue fuera de Api/Application.

## 4. Historias de usuario (Given/When/Then)

### US-1: Aprovisionamiento self-service de una organización

- **Given** un visitante anónimo
- **When** `POST /api/v1/organizations` con `{organizationName, slug, adminEmail, adminPassword}` válidos y slug no ocupado
- **Then** responde `201 Created` con `{ id, name, slug, createdAt }` (**sin cabecera `Location`**: la ruta `GET /organizations/{id}` no existe en MVP y una Location colgante sería un defecto de contrato); se crean `Organization` activa, `User` activo y `Membership` `Active` con rol `TenantAdmin`; el usuario puede login inmediatamente.
- **Given** dos provisiones concurrentes con el mismo slug
- **When** ambas resuelven
- **Then** exactamente una obtiene `201` y las demás `409 SlugTaken` (el índice único global es el árbitro final ante carreras; nunca `500`).
- **Given** un slug ya registrado (o con formato inválido)
- **When** se envía el mismo formulario
- **Then** `409` ProblemDetails `code: SlugTaken` (o `400` `InvalidSlug`), sin revelar datos de la otra organización.
- **Given** más de 5 provisiones de éxito desde la misma IP en 60 minutos
- **When** llega otra petición
- **Then** `429` con `Retry-After` (la creación con slug ocupado también cuenta, para no usar el endpoint como oráculo de slugs).
- **Given** una contraseña que no cumple la política (mínimo 8, mayúscula + minúscula + dígito + símbolo)
- **When** se envía
- **Then** `400` ProblemDetails con los requisitos en `detail` localizado ES/EN.

### US-2: Login multi-tenant desde Membership

- **Given** un usuario con membership `Active` en la organización X
- **When** login correcto
- **Then** el JWT contiene `tenant_id` = X y `tenant_slug` = slug de X (derivados exclusivamente de la membership; nunca del cliente).
- **Given** un usuario cuya única membership está `Deactivated`
- **When** intenta login
- **Then** `403 NoActiveMembership` (contrato 002 intacto).

### US-3: Guard `X-Tenant-Slug` reforzado con datos reales

- **Given** un token del tenant A cuyo claim `tenant_slug` se emitió desde la membership en BD (slug inmutable en esta spec)
- **When** petición con `X-Tenant-Slug` correcto/incorrecto/ausente
- **Then** contrato observable de 001 intacto (403 solo ante inconsistencia o cabecera sin claim que la respalde); el middleware mantiene la comparación **claim-vs-cabecera** (sin lookup por petición: el slug de BD se resuelve en la emisión del token y es equivalente al valor de BD durante la vida del token; si una spec futura hace el slug mutable, se reintroduce el lookup).

### US-4: Autorización por políticas de permiso

- **Given** un `Agent` autenticado
- **When** llama `POST /api/v1/users`
- **Then** `403` ProblemDetails `code: Forbidden` (política `User:Invite` no satisfecha), sin filtrar existencias.
- **Given** un `TenantAdmin` desactivado por otro admin ( membership `Deactivated`) con access token aún no expirado
- **When** llama cualquier endpoint protegido de `/users`
- **Then** `403` (la resolución de permisos es por BD, no por claims envejecidos).

### US-5: Gestión de usuarios por el Admin (web)

- **Given** un `TenantAdmin` en la web
- **When** abre la sección Usuarios
- **Then** ve la lista paginada de usuarios de **su** organización (email, rol, estado, fecha alta) con `X-Total-Count`; nunca ve usuarios de otra organización (endpoint `404` para ids ajenos, no `403`, para no filtrar existencias).
- **Given** el mismo Admin
- **When** invita un usuario (`POST /api/v1/users` con email, rol y contraseña inicial válida)
- **Then** `201 Created` + `Location /api/v1/users/{id}`; membership `Invited` con `PasswordChangeRequired=true`; el nuevo usuario puede login (solo para cambiar contraseña).
- **Given** un usuario `Invited`
- **When** el Admin lo activa (`PATCH ... {status: "active"}`)
- **Then** membership `Active` (mantiene `PasswordChangeRequired` hasta el primer cambio); auditado como `MemberActivated`.
- **Given** un usuario `Active`
- **When** el Admin lo desactiva
- **Then** membership `Deactivated`; pierde acceso inmediato (US-4) y su refresh token en curso queda revocado en el próximo uso (revalidación de membership en refresh).
- **When** el Admin cambia el rol de un usuario
- **Then** `200` con el nuevo rol; auditado como `MemberRoleChanged`; efectivo en la siguiente petición.

### US-6: Primer cambio de contraseña obligatorio

- **Given** un usuario `Invited` con `PasswordChangeRequired=true`
- **When** login correcto
- **Then** `200` con tokens y `password-change-required: true` (kebab-case JSON, convención del repo); mientras no cambie contraseña, **todo** endpoint autenticado distinto de `POST /api/v1/me/change-password` y `POST /api/v1/auth/refresh|logout` responde `403` `code: PasswordChangeRequired`.
- **Given** el mismo usuario
- **When** `POST /api/v1/me/change-password` con contraseña actual correcta y nueva válida
- **Then** `204`; `PasswordChangeRequired=false`, membership pasa a `Active`, se revocan los demás refresh tokens del usuario y queda auditado como `FirstPasswordChanged` (sin PII en diff).
- **Given** contraseña actual incorrecta o nueva que viola la política
- **When** se envía
- **Then** `400`/`401` ProblemDetails localizado, sin bloquear por intentos el flujo (el lockout de 002 no aplica aquí; sí rate-limit: máx. 5 intentos/min).

### US-7: Aislamiento A-no-ve-B con datos reales (obligatorio)

- **Given** organizaciones A y B, cada una con su `TenantAdmin` y usuarios
- **When** el admin de A lista usuarios, invita, activa o cambia rol de un id de B
- **Then** lista vacía de B / `404` en las mutaciones; ninguna fila de B es legible o escribible desde A (tests con datos reales en dual-BD).
- **Given** la misma BD
- **When** cualquier query de feature intenta `IgnoreQueryFilters` fuera del camino autorizado
- **Then** el test de convención/arquitectura lo detecta y falla CI.

### US-8: Auditoría de todas las mutaciones de tenancy

- **Given** cualquier mutación de esta spec (provisionar, invitar, activar, desactivar, cambiar rol, primer cambio de contraseña)
- **When** se ejecuta
- **Then** se persiste `AuditLog{tenant, actor, action, entity, diff, at}` con `action ∈ {OrganizationProvisioned, MemberInvited, MemberActivated, MemberDeactivated, MemberRoleChanged, FirstPasswordChanged}`; el `diff` no contiene contraseñas ni hashes (solo metadatos: ip, user-agent, rol anterior/nuevo, estado anterior/nuevo).

## 5. Contrato API (v1, kebab-case, ProblemDetails RFC7807, paginación `?page&pageSize` + `X-Total-Count`)

### `POST /api/v1/organizations` (anónimo, rate-limit)

Request:

```json
{ "organizationName": "Acme Soporte", "slug": "acme", "adminEmail": "ana@acme.test", "adminPassword": "S3gura!2026" }
```

- **201**: `Location: /api/v1/organizations/{id}`, body `{ id, name, slug, createdAt }`.
- **Errores**: `400` validación (`InvalidSlug`, `WeakPassword`, campos), `409` `SlugTaken` (precomprobación o constraint único ante carreras), `429` `ProvisionRateLimited`.

### `GET /api/v1/users` (`User:List`)

- **200**: `[{ id, email, role, status, createdAt, activatedAt }]` + `X-Total-Count`; soporta `?status=&role=&page=&pageSize=`; `pageSize` con techo de 100 (se clampea; evita extracción completa del tenant en una petición).
- **Errores**: `401`, `403` (sin permiso o sin membership activa), `400` paginación inválida.

### `POST /api/v1/users` (`User:Invite`)

Request: `{ "email": "leo@acme.test", "role": "Agent", "initialPassword": "S3gura!2026" }`

- **201**: `Location /api/v1/users/{id}`, body `{ id, email, role, status: "invited", password-change-required: true }`.
- **Errores**: `400` validación/`WeakPassword`, `403` sin permiso, `409` `EmailNotAvailable` (código único para email ya miembro de la organización **o** no disponible globalmente por pertenecer a otra organización/usuario existente: no distingue causa ni revela otras organizaciones; el índice único global de email/UserId es el árbitro final ante carreras).

### `PATCH /api/v1/users/{id}` (`User:Manage`)

Request (parcial): `{ "status": "active" | "deactivated" }` y/o `{ "role": "TenantAdmin" | "Agent" | "Reporter" }`.

- **200**: body actualizado. **Semántica**: el cuerpo exige al menos un campo (`400` si viene vacío); si llegan `status` y `role`, se aplican atómicamente en una única mutación con una única entrada de auditoría; `ChangeRole` es válido también sobre `Invited` (fijar rol antes de activar); el invariante de último admin se evalúa sobre la **combinación resultante**, no campo a campo.
- **Errores**: `400`, `403` (sin permiso), `404` (id ajeno o inexistente), `409` `SelfManagement` (operar sobre sí mismo), `422` `LastActiveAdmin` (dejaría la org sin admin activo).

### `POST /api/v1/me/change-password` (autenticado)

Request: `{ "currentPassword": "...", "newPassword": "..." }`

- **204**; revoca los demás refresh tokens; desbloquea el acceso completo.
- **Errores**: `400` (política/campos), `401` (contraseña actual incorrecta), `429` (rate-limit 5/min **por usuario y por IP** — partición doble, como el login).

### Cambios en contratos existentes (no breaking)

- `POST /api/v1/auth/login` y `/refresh`: añaden `password-change-required: boolean` en la respuesta (kebab-case, coherente con `access-token`/`expires-in` de 002); el JWT pasa a incluir `tenant_slug`.
- Swagger/OpenAPI con ejemplos para todos los endpoints nuevos; `403 PasswordChangeRequired` documentado como ProblemDetails.

## 6. Reglas de dominio y cuotas

- Política de contraseñas (compartida con el seed dev `Admin123!`): mín. 8, mayúscula + minúscula + dígito + símbolo, validada en Domain (VO `Password`), no en UI.
- `Slug` único global (índice único en BD); `Membership.UserId` único global en MVP. Colisión por carrera (dos provisiones o dos invitaciones concurrentes) → constraint único como árbitro, traducido a `409` localizado, jamás `500`. Slugs reservados no admitidos: `api`, `admin`, `www`, `mail`, `static`, `auth`, `support`, `help`, `app`.
- Transiciones de `Membership.Status`: `Invited → Active` (activación Admin o primer cambio de contraseña) ; `Active ⇄ Deactivated` (Admin). `Deactivated → Active` requiere `User:Manage`.
- Billing: la creación de usuarios debería pasar por `IQuotaGuard`, pero `Plan.maxUsers` no existe hasta 014; en esta spec el guard NoOp se invoca como hook (`AllowInviteUser`) para no crear deuda de contrato.
- Todo query de feature filtra por `OrganizationId` vía filtro global + `ITenantContext`; los repos de `Organization`/`Membership` no exponen API sin tenant (el provisioning es caso de uso aparte, no query de lista).

## 7. Migraciones (EF agnóstico, dual-BD)

- Migración única `AddTenancySchema` **aditiva** (tabla nueva + índices; sin tocar columnas existentes): tablas `Organizations`, `Memberships`; índices únicos (`Organizations.Slug`, `Memberships.UserId`); FK `Memberships.UserId → Users.Id` y `OrganizationId → Organizations.Id`.
- **Retirada de `User.TenantId` en segunda migración** (`RemoveUserTenantId`), en la misma ola de PR que las tareas que corrigen sus consumidores (Application/Infrastructure) para no romper compilación entre lotes (H4).
- **Regla de traslado de datos (H5)**: solo se traslada el tenant del seed (`11111111-1111-1111-1111-111111111111`, dev): se crea su `Organization` (slug `test-tenant`) y las memberships de sus usuarios. Usuarios con `TenantId` arbitrario o `null` quedan **sin membership** (login → `403 NoActiveMembership`), documentado en la migración. Sin SQL específico de motor (solo APIs de `MigrationBuilder`).
- Seed dev idempotente: `test-tenant` (id estable) + `admin@fixedfy.test` con membership `TenantAdmin` `Active`.
- Test dual-BD obligatorio (Postgres + SQL Server) de ambas migraciones y de los casos de uso nuevos.

## 8. Seguridad (ASVS 5.0.0 L2 — controles aplicables)

- Derivación del tenant **solo** desde membership (JWT claim) y revalidación por BD por petición para permisos: mitiga tokens envejecidos (V2/V4 autorización).
- Rate-limit en endpoints anónimos/sensibles: provisioning 5/60min/IP; change-password 5/min/usuario; login ya cubierto por 002.
- Validación de entrada con FluentValidation en todos los comandos; errores RFC7807 localizados ES/EN.
- Sin PII en logs ni en `diff` de auditoría; contraseñas jamás persistidas ni logueadas (Argon2id vía hasher existente).
- Correo del usuario solo se muestra a `TenantAdmin` de su propia organización (dato de contacto, no secreto, pero PII: no va a logs ni push).
- Referencias contrastadas en `plan.md` (sin inventar IDs); los IDs exactos ASVS se citan tras verificación contra el estándar.

## 9. Interfaz web (frontend-web)

- Feature `features/users/`: página `/users` visible **solo** con permiso `User:List` (resuelto del estado de sesión; la API vuelve a aplicar la autorización).
- Componentes: tabla paginada de usuarios (React Query, keys `['users', filters]`), formulario de invitación (`react-hook-form + zod`, valida política de contraseña localmente y muestra errores del servidor), acciones de activar/desactivar/cambiar rol con confirmación y manejo de `409/422` (auto-gestión, último admin) y `404`.
- Página de "cambio de contraseña obligatoria": si la sesión reporta `password-change-required`, el router redirige a `/change-password` y bloquea el resto de navegación.
- i18n: todas las keys nuevas en `es.json` + `en.json` (CI falla si falta alguna). Sin strings user-facing sin `t()`.
- **Móvil**: sin cambios funcionales (login 002 ya funciona con los claims nuevos; el flag `passwordChangeRequired` se consume solo en web en esta spec). Documentado para no sorprender en la verificación.

## 10. i18n (backend + web)

- Backend: `ProblemDetailsTexts` / `AuthTexts` amplían con las claves nuevas (`SlugTaken`, `LastActiveAdmin`, `SelfManagement`, `PasswordChangeRequired`, `WeakPassword`, `EmailAlreadyMember`, `ProvisionRateLimited`, `Forbidden`…) en `.resx` ES+EN con paridad verificada en CI.
- Web: keys bajo `users.*` y `changePassword.*` en `es.json`/`en.json`.

## 11. Tests de aceptación (mínimos)

- Unit (Domain): invariantes de `Organization` (slug, roles, último admin), transiciones de `Membership`, política de contraseñas, `Slug` VO. Nombres `Method_Scenario_Expected`.
- Application: handlers de provisioning/invitación/activación/cambio rol/change-password con fakes (repo, guard, rate limiter, audit logger); casos de error de US-1…US-6.
- Integración Api (dual-BD donde toque EF): flujos completos de US-1…US-6 vía `FixedfyApiFactory`.
- **Aislamiento**: batería A-no-ve-B de US-7 en dual-BD (lista, invite, patch cruzado) **incluyendo el caso de email con membership en otra organización** (`409 EmailNotAvailable` genérico, sin revelar la otra org) y la **carrera de slug** (constraint único → `409`, nunca `500`).
- Arquitectura/convención: test que falla si una query de feature usa `IgnoreQueryFilters` (extiende el escáner existente).
- Cobertura: ≥80% Domain/Application nuevos; contrato Swagger actualizado con ejemplos.
- Seguridad: pruebas negativas de rol (Agent/Reporter contra `/users*`), usuario desactivado con token vivo, primer-login sin cambio de contraseña bloqueando el resto de endpoints, **endpoint autenticado testigo sin política explícita → inaccesible/403 por defecto (fallback policy del host)**, **gate probado con endpoint real fuera de la allowlist (no mock)**, **guard `X-Tenant-Slug` fail-closed si el lookup de BD falla**, techo de `pageSize`, y **ninguna lectura de `User.TenantId` en login/refresh (compilación/escáner falla si queda)**.
