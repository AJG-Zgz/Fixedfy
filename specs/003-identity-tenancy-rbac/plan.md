# Plan 003: Identity & Tenancy — Organizaciones, Membership y RBAC por políticas

> Spec aprobada: `specs/003-identity-tenancy-rbac/spec.md` (2026-12-10) · Cambio OpenSpec: `openspec/changes/identity-tenancy-rbac/`
> Rama: `feat/specs-003-identity-tenancy-rbac` · PR ≤400 líneas por lote con `Closes specs/003`

## 1. Bounded contexts tocados

| Contexto | Impacto |
|---|---|
| `Identity & Tenancy` | **Principal**: agregados `Organization` (nuevo) y `User` (modificado), entidad `Membership`, CQRS de tenancy, autorización por políticas, migración. |
| — (transversal) | `IQuotaGuard` gana `AllowInviteUser` (NoOp); auditoría amplía acciones; `TenantHeaderConsistencyMiddleware` refuerza lookup real. |

Ningún otro contexto (Ticketing/Notification/File/Reporting/Billing) se toca. Ticketing sigue sin conocer tenancy internals: solo `ITenantContext` (ya existente).

## 2. Decisiones de arquitectura

| # | Decisión | Justificación |
|---|---|---|
| D1 | Provisioning self-service `POST /api/v1/organizations` anónimo con rate-limit 5/60min/IP | Aprobado por usuario: coincide con la definición de MVP ("una organización nueva se provisiona"); el endpoint funciona como oráculo de slugs no porque 409 también consume cuota. |
| D2 | Invitación con contraseña temporal fijada por el Admin; `Status=Invited` + `PasswordChangeRequired`; primer cambio obligatorio | Aprobado por usuario. Sin email (llega en 009). El cambio de contraseña revoca los demás refresh tokens. |
| D3 | Alcance backend + web; móvil sin cambios funcionales | Aprobado por usuario. La API es compatible: el móvil de 002 consume los claims nuevos sin cambios. |
| D4 | `Membership{UserId, OrganizationId, Role, Status}` reemplaza a `User.TenantId` | El tenant y el rol son hechos de pertenencia, no de identidad; única fuente para JWT claims y para la resolución de permisos. UserId único global en MVP (un usuario, una organización). |
| D5 | **Permisos por BD, no por claims**: las políticas se resuelven por petición contra `Membership` (rol + estado activo) | Desactivar o cambiar rol corta el acceso al instante (token 15m envejecido no retiene privilegios). Coste: un lookup indexado por petición, cacheable por petición (IMemoryCache de corto TTL solo si el audit de rendimiento lo pide — no se introduce por defecto). |
| D6 | `Slug` y `Password` (política) como Value Objects en Domain; validación en Domain, espejo en FluentValidation | Las invariantes viven en Domain (AGENTS §2); FluentValidation valida entrada y formas, no duplica reglas de negocio. |
| D7 | Sin dependencias nuevas | MediatR 12.4.1, FluentValidation 11.11.0, EF Core 8.0.11, Serilog, Swashbuckle ya presentes con licencias OSS verificadas en CI. |

## 3. Agregados y modelo

- **`Organization`** (raíz nueva, `Fixedfy.Domain.Identity`): `Id`, `Name` (1–120), `Slug` (VO), `IsActive`, `CreatedAt`, colección de `Membership`. Comportamientos: `Provision(name, slug, adminUser...)` (factory), `AddMembership(userId, role)`, `ChangeRole(membershipId, role)`, `SetStatus(membershipId, status)`. Invariantes: slug único (BD), ≥1 `TenantAdmin` activo si `IsActive`, transiciones de estado válidas. Hijas solo vía raíz.
- **`Membership`** (entidad hija): `Id`, `OrganizationId`, `UserId`, `Role` (`TenantAdmin|Agent|Reporter`), `Status` (`Invited|Active|Deactivated`), `PasswordChangeRequired`, `CreatedAt`, `ActivatedAt`. Única por usuario (índice único).
- **`User`**: se eliminan `TenantId` y `SetTenantId`; `IMembershipResolver` real lee `Membership` (SUT de 002: `DefaultMembershipResolver` se retira o redirige).
- **VOs**: `Slug` (`^[a-z0-9](?:[a-z0-9-]{1,48}[a-z0-9])$`), `Role`, `MembershipStatus`, `Password` (política: ≥8, mayúscula+minúscula+dígito+símbolo; compatible con seed `Admin123!`).
- **Eventos de dominio**: `OrganizationProvisioned`, `MemberInvited`, `MemberActivated`, `MemberDeactivated`, `MemberRoleChanged`, `FirstPasswordChanged`.

## 4. Contrato API (resumen; detalle en spec §5)

- `POST /api/v1/organizations` (anónimo) → 201+Location | 400 | 409 `SlugTaken` | 429.
- `GET /api/v1/users` (`User:List`) → 200 + `X-Total-Count` | 401/403 | 400.
- `POST /api/v1/users` (`User:Invite`) → 201+Location | 400 | 403 | 409 `EmailAlreadyMember`.
- `PATCH /api/v1/users/{id}` (`User:Manage`) → 200 | 400/403/404 | 409 `SelfManagement` | 422 `LastActiveAdmin`.
- `POST /api/v1/me/change-password` (autenticado) → 204 | 400/401 | 429.
- `POST /api/v1/auth/login|refresh` → añaden `passwordChangeRequired` (no breaking); JWT añade claim `tenant_slug`.
- Gate transversal: sin cambio de contraseña completado, todo endpoint autenticado salvo `me/change-password`, `auth/refresh|logout` responde `403 PasswordChangeRequired`.
- Kebab-case, ProblemDetails RFC7807 localizado, Swagger con ejemplos; ids ajenos → `404` (no filtran existencias).

## 5. Autorización

- Políticas de permiso registradas en Api: `User:List`, `User:Invite`, `User:Manage`, `Tenant:Configure`, `Incident:*` (catálogo), `Report:View`. Solo las de `User:*` tienen endpoints que las exigen en esta spec; el catálogo completo queda definido y probado con `IMembershipPermissionsResolver`.
- `IMembershipPermissionsResolver.HasPermissionAsync(userId, tenantId, permission)`: lee `Membership` (rol + estado `Active` + organización activa). Es la única autoridad; no se confía en claims de rol.
- Handlers CQRS re-verifican pertenencia al tenant (Commands y Queries, AGENTS §13): nunca confían en `TenantId` del cliente.

## 6. Migraciones (EF agnóstico, dual-BD)

- `AddTenancySchema`: `Organizations` (PK, `Slug` unique, `Name`, `IsActive`, `CreatedAt`), `Memberships` (PK, FK→Users, FK→Organizations, `UserId` unique, `Role`, `Status`, `PasswordChangeRequired`, `CreatedAt`, `ActivatedAt`).
- Datos: usuarios con `TenantId` existente → organización + membership en la misma migración (dev: seed; no hay producción con datos aún). Posterior `DropColumn Users.TenantId`.
- Seed dev idempotente: `test-tenant` (id estable `11111111-…`) + `admin@fixedfy.test` + membership `TenantAdmin/Active`.
- Tests dual-BD (Postgres + SQL Server) de migración y casos de uso (Testcontainers, CI existente).

## 7. i18n

- Backend: nuevas claves en `ProblemDetailsTexts`/`AuthTexts` (o resources equivalentes): `SlugTaken`, `InvalidSlug`, `WeakPassword`, `EmailAlreadyMember`, `SelfManagement`, `LastActiveAdmin`, `PasswordChangeRequired`, `ProvisionRateLimited`, `Forbidden`, `UserNotFound`. Paridad ES/EN verificada en CI (tests de recursos existentes).
- Web: keys `users.*`, `changePassword.*` en `es.json` + `en.json`.

## 8. Estrategia de pruebas

- **Unit (Domain)**: invariantses de `Organization`/`Membership`, VOs `Slug`/`Password`/`Role`, eventos. Nombres `Method_Scenario_Expected`. Cobertura ≥80%.
- **Unit (Application)**: handlers con fakes (repos, `IQuotaGuard`, `IRateLimiter`, `IAuditLogger`); errores US-1…US-6; validator tests.
- **Integración (Api, dual-BD)**: flujos US-1…US-6 completos vía `FixedfyApiFactory`.
- **Aislamiento**: batería A-no-ve-B (lista/invite/patch cruzado, dual-BD). Extensión del test de convención que falla ante `IgnoreQueryFilters` en feature code.
- **Seguridad negativa**: Agent/Reporter contra `/users*` (403), usuario desactivado con token vivo (403), primer-login bloqueado sin cambio de contraseña, autogestión bloqueada, último admin protegido.
- **Web**: Vitest+RTL para tabla, invitación, acciones y gate de cambio de contraseña; paridad i18n.

## 9. Seguridad (ASVS 5.0.0 objetivo L2)

Controles clave (IDs exactos a contrastar por security-architect antes de AUD-01; no se inventan):

| Área | Control |
|---|---|
| Autorización | Resolución por BD por petición; políticas por permiso; negación por defecto; catálogo documentado |
| Tenant | Derivación solo de membership; guard `X-Tenant-Slug` reforzado; filtro global; tests A-no-ve-B |
| Autenticación | Argon2id (existente); lockout/rate-limit login (002); rate-limit provisioning y change-password; revocación de refresh en cambio de contraseña y desactivación |
| Validación | FluentValidation en todos los comandos; VOs en Domain; `400` ProblemDetails |
| Privacidad/PII | Sin contraseñas/hashes/PII en logs ni `diff`; emails solo visibles al admin de la misma org |
| Errores | `404` para ids ajenos; `403` genérico sin filtrar permisos existentes |

## 10. Riesgos y mitigaciones

| Riesgo | Mitigación |
|---|---|
| Migración retira `User.TenantId` usado por 002 (login/refresh/seed) | **Dos migraciones en dos olas** (H4): `AddTenancySchema` aditiva (tablas + backfill del seed) y `RemoveUserTenantId` junto a las tareas que corrigen consumidores; `TenantId` queda obsoleto pero presente hasta esa ola; tests de 002 en verde en cada lote |
| Provisioning anónimo como oráculo de slugs | 409 cuenta para el rate-limit; sin fuga de datos en el cuerpo del 409 |
| Doble fuente de verdad de tenant (claim vs BD) | Claim solo para `tenant_id`/`tenant_slug` iniciales; la autoridad operativa es la membership activa resuelta por BD; **criterio bloqueante: ninguna lectura de `User.TenantId` para derivar tenant/estado en login/refresh tras la ola 2 (F-02)** |
| Deuda de contrato con billing | `IQuotaGuard.AllowInviteUser` se introduce ya con NoOp |
| Email ocupado globalmente al invitar (miembro de otra org) | `409 EmailNotAvailable` genérico sin distinguir causa global/intra-org (F-01/H9); test dual-BD |
| Carrera de slug / colisión por concurrencia | Constraint único árbitro → `409 SlugTaken`, nunca `500` (F-05/H13) |
| Membership resuelta pre-autenticación choca con filtro global (login) | **Ruta de plataforma exenta**: `IMembershipResolver`/`IMembershipPermissionsResolver` consultan por `UserId` con exención por nombre de tipo en la allowlist del escáner de `IgnoreQueryFilters` (H1) |
| Denegación por defecto frágil (endpoint nuevo sin política) | Fallback policy del host: autenticado sin política explícita → denegado (C-01/H6); test con endpoint testigo real (C-02) |
| Gate con allowlist por path frágil + DbContext en Api | Gate como **fallback policy + metadata por endpoint** (exención solo en `me/change-password`, `auth/refresh`, `auth/logout`); estado vía puerto de Application (H6) |
| Doble lectura de membership por petición | **Snapshot único por petición** `{Role, Status, PasswordChangeRequired, OrgIsActive}` para política y gate (H12); sin caché por defecto |
| Lookup por petición de slug en el guard | **Sin lookup**: slug de BD se resuelve en la emisión del token; middleware mantiene claim-vs-header (H8) |
| Provisioning deja filas huérfanas ante fallo parcial | Boundary transaccional único: un solo `SaveChanges` del `DbContext` scoped + test de rollback parcial (H3); toca **2 agregados**, desviación documentada |
| Traslado de datos con TenantIds arbitrarios | Solo se traslada el tenant del seed (`11111111-…`); el resto queda sin membership (login → `403 NoActiveMembership`), documentado (H5) |
| Extracción completa de tenant vía `pageSize` grande | Techo de 100 con clamp (F-06) |
| Fuerza bruta de `currentPassword` | Rate-limit de change-password por usuario **y** IP (F-07) |
| IP/user-agent en audit diff son PII (RGPD) | Retención alineada con 004 — registrado, no bloqueante (F-08) |

## 10-bis. Decisiones del Security Design Gate y de la revisión técnica (2026-12-10)

- **Gate de seguridad: SUPERADO CON CAMBIOS** · **Revisión técnica: APROBADO CON CAMBIOS**. Hallazgos F-01…F-09/C-01/C-02 y H1–H14 incorporados a spec/plan/tasks/design.
- **Adoptadas por el orquestador** (sin riesgo residual): dos olas de migración (H4), guard sin lookup (H8), sin `Location` en provisioning (H10), `409 EmailNotAvailable` unificado (H9/F-01), snapshot único de membership (H12), constraint→409 (H13), redacción del diff (H14), exención del escáner por nombre de tipo (H1), semántica PATCH (H11: ≥1 campo, aplicación atómica, último admin sobre la combinación resultante, `ChangeRole` válido en `Invited`).
- **Pendientes de aprobación humana → RESUELTAS (2026-12-10, aprobadas por el usuario)**: 1) squatting de email en provisioning (F-04): **aceptado como deuda**, mitigación prevista en 009; 2) topología del rate-limit (F-03): **documentar Redis como requisito de despliegue multi-instancia**; 3) check de credenciales comprometidas: **registrado como deuda**; 4) retención IP/UA en AuditLog (F-08): **alinear con 004**, sin cambio en 003.

## 11. Despliegue y reversión

- Migración hacia atrás no soportada más allá de revertir el PR (schema additive en su mayor parte; la retirada de columna es la parte irreversible — sin datos de producción que migrar aún).
- `Billing:Enabled=false` por defecto: el hook NoOp hace invisible cualquier efecto de cuotas.
