# Diseño: identity-tenancy-rbac (spec 003)

## Contexto y estado actual

- 001–002 archivadas. Existen: JWT RS256 con `sub`+`tenant_id` (sin `tenant_slug`), `JwtTenantContext` (claim→`ITenantContext`), `TenantHeaderConsistencyMiddleware` (claim-vs-header, pendiente de lookup real), convención de filtro global EF (`TenantModelConvention`, verificada con entidades de prueba), `AuditLog` + `EfAuditLogger` + `AuditingBehavior` (solo auth), `DevSeedRunner` (admin sin Organization), `IMembershipResolver` provisional (`User.TenantId`), rate limiter en memoria, Argon2id, lockout, `FixedfyApiFactory` para pruebas.
- No existen: `Organization`, `Membership`, roles/permisos, endpoints de tenancy, gestión de usuarios, cambio de contraseña obligatorio.

## Decisiones de arquitectura

1. **D4 Modelo**: `Organization` (raíz, agrega `Membership`) en `Fixedfy.Domain.Identity`; `User` pierde `TenantId`. Membership única por usuario (MVP). JWT claims derivados de la membership activa; la **autoridad operativa es BD**: permisos y estado resueltos por petición (D5) para cortar acceso al instante ante desactivación/cambio de rol.
2. **D1 Provisioning self-service** anónimo con rate-limit (5/60min/IP, los 409 cuentan). El caso de uso toca **2 agregados** (`Organization`+su `Membership`, y `User`) — desviación documentada de "un agregado por transacción" — con **boundary transaccional único**: un solo `SaveChanges` del `DbContext` scoped al final del handler + test de rollback parcial (H3). El invariante de último admin vive en `Organization`.
3. **D2 Invitación**: `Membership(Invited, PasswordChangeRequired=true)`; contraseña temporal Argon2id fijada por el Admin; `POST /api/v1/me/change-password` la reemplaza, marca `Active` y **revoca los demás refresh tokens** del usuario.
4. **D7 Sin dependencias nuevas** (MediatR, FluentValidation, EF 8.0.11, Swashbuckle, Serilog ya presentes y con license-check en CI).
5. **Gate `PasswordChangeRequired` como fallback policy + metadata por endpoint** (H6/C-01/C-02): default-deny estructural — un endpoint autenticado nuevo sin declarar su postura frente al gate queda bloqueado (fallo seguro). Exención solo por metadata en `me/change-password`, `auth/refresh`, `auth/logout`. El estado se lee vía puerto de Application (nunca `DbContext` en Api). Un **snapshot único de membership por petición** `{Role, Status, PasswordChangeRequired, OrgIsActive}` alimenta el gate y las políticas de permiso (H12), sin caché por defecto.
6. **Fallback policy de permisos** (C-01/H6): todo endpoint autenticado sin política de permiso explícita queda denegado por defecto a nivel de pipeline, no solo por atributo.
7. **Guard `X-Tenant-Slug` sin lookup por petición** (H8): el slug de BD se resuelve en la emisión del token (login/refresh); el middleware mantiene la comparación claim-vs-cabecera con el contrato observable de 001 intacto. El slug es inmutable en esta spec; si una spec futura lo vuelve mutable, se reintroduce el lookup.
8. **Dos olas de migración** (H4): `AddTenancySchema` aditiva (tablas + backfill del seed) en la primera; `RemoveUserTenantId` (drop de columna) junto a las tareas que corrigen consumidores (Application/Infrastructure). `User.TenantId` queda obsoleto pero presente hasta la ola 2. **Regla de traslado (H5)**: solo el tenant del seed se traslada; usuarios con `TenantId` arbitrario/null quedan sin membership (`403 NoActiveMembership`), documentado en la migración.
9. **Ruta de plataforma exenta del filtro global** (H1): `IMembershipResolver` e `IMembershipPermissionsResolver` resuelven membership **por `UserId` antes de que exista contexto de tenant** (login/refresh; el filtro global con contexto null devolvería 0 filas). Quedan declarados como camino autorizado de plataforma con exención por **nombre de tipo completo** en la allowlist del escáner de `IgnoreQueryFilters`, con comentario justificativo en el código y test que falla si el escáner pierde la allowlist.
10. **Ondulación de `TenantId` (H7)**, catalogada: los eventos `UserLoggedIn/AccountLocked/LoginFailed/TokenRefreshed/TokenReused/UserLoggedOut` llevan `TenantId` que hoy sale de `User.TenantId ?? Guid.Empty`; tras 003 el tenant lo aporta Application (derivado de la membership resuelta) — cambio de firma de eventos y de `AuditingBehavior` (S02 incluido). `RefreshToken.TenantId` se conserva (dato del token, no de identidad) y el refresh revalida contra la membership.

## Componentes y límites

| Capa | Contenido nuevo |
|---|---|
| Domain.Identity | `Organization`, `Membership`, VOs `Slug/Role/MembershipStatus/Password`, 6 eventos; `User` ajustado |
| Application.Identity | `ProvisionOrganization`, `InviteUser`, `ManageUser`, `ChangeOwnPassword` + validadores; puertos `IOrganizationRepository`, `IMembershipPermissionsResolver`; `IMembershipResolver` real; `IQuotaGuard.AllowInviteUser` |
| Infrastructure | Config EF + migración + seed; repos EF; `JwtTokenGenerator` añade `tenant_slug`; rate-limits; hashing reutilizado |
| Api | Endpoints + políticas de permiso + gate de primer login + refuerzo tenancy middleware + ProblemDetails ES/EN + Swagger ejemplos |
| Web | `features/users/` + gate de cambio de contraseña + i18n |

Límites: Application sin EF/ASP.NET (guards de pureza existentes); `Membership` nunca referenciada fuera de Identity; Ticketing solo `ITenantContext`.

## Contratos / API / eventos

- Contrato completo en `specs/003-identity-tenancy-rbac/spec.md` §5. Resumen: `POST /organizations` (201 **sin Location** —la ruta GET no existe en MVP— /400/409/429), `GET|POST|PATCH /users` (200/201/400/403/404/409/422; pageSize ≤100 con clamp; PATCH exige ≥1 campo, aplicación atómica, último admin sobre la combinación resultante), `POST /me/change-password` (204/400/401/429), login/refresh con `password-change-required` (kebab-case JSON, aditivo, no breaking). Códigos: `409 EmailNotAvailable` unificado (sin distinguir causa global/intra-org), `409 SlugTaken` también por constraint único ante carreras.
- JSON kebab-case (AGENTS §4): `password-change-required` en cuerpos; claims JWT `tenant_id`/`tenant_slug` mantienen su convención propia (ya establecida).
- Eventos de dominio → audit (esta spec) y futuros consumidores (Notification 009): `OrganizationProvisioned, MemberInvited, MemberActivated, MemberDeactivated, MemberRoleChanged, FirstPasswordChanged`.

## Modelo de datos y persistencia

- `AddTenancySchema` (aditiva): `Organizations(Id, Name, Slug unique, IsActive, CreatedAt)`; `Memberships(Id, UserId unique FK, OrganizationId FK, Role, Status, PasswordChangeRequired, CreatedAt, ActivatedAt)`. Segunda migración `RemoveUserTenantId` (drop de columna + limpieza de `UserConfiguration`) en la ola que corrige consumidores (H4).
- Datos: solo el tenant del seed se traslada a organizations/memberships (dev); el resto queda sin membership, documentado (H5). Postgres + SQL Server en CI.
- Filtro global: `Membership` por `OrganizationId` del `ITenantContext` (convención existente). `Organization` no se filtra (entidad tenant; su lectura es lookup por slug/id del provisioning). Ruta de plataforma exenta y documentada para la resolución pre-autenticación (H1, ver decisiones §2.9).

## Flujo de autenticación y autorización

1. Login/refresh → `IMembershipResolver` (ruta de plataforma exenta, H1) lee la membership activa → claims `tenant_id` + `tenant_slug` (resueltos de BD en la emisión).
2. Petición autenticada → snapshot único de membership por petición (H12) → política de permiso (`User:*`, negación por defecto) y gate `PasswordChangeRequired` (fallback policy + metadata, H6).
3. Fallback policy de permisos: endpoint autenticado sin política explícita → denegado (C-01).
4. Refresh revalida membership: desactivado → sin renovación (`403 NoActiveMembership`); nunca hay fallback a `User.TenantId` (F-02).
5. Provisioning anónimo: rate-limit → validación → transacción única (H3) → 201 sin Location.

## Contexto y aislamiento multi-tenant

- Nunca se confía en `TenantId`/`X-Tenant-Slug` del cliente: derivación por membership; la cabecera se contrasta contra el claim `tenant_slug` emitido desde BD (middleware claim-vs-header, sin lookup por petición, H8).
- Repos de `Membership`/users SIEMPRE con tenant del contexto; ids ajenos → `404` (no existencia). Handlers re-verifican pertenencia en Commands y Queries. Excepción única documentada: resolvers de plataforma pre-autenticación (H1).
- Batería A-no-ve-B dual-BD + test que detecta `IgnoreQueryFilters` en feature code con allowlist por nombre de tipo.

## Threat model

| Activo | Actor | Trust boundary | Amenaza | Impacto | Mitigación | Evidencia/prueba |
|---|---|---|---|---|---|---|
| Endpoint de provisioning | Anónimo | Internet → Api | Abuso/enumeración de slugs | Spam de orgs, oracle de slugs | Rate-limit 5/60min/IP (409 cuenta); 409 sin datos | Tests 429 + 409 |
| Gestión de usuarios | Agente/Reporter autenticado | Token → Api | Escalada de privilegios | Admin fantasma | Políticas por permiso por BD; negación por defecto | Tests negativos 403 |
| Membership ajena | Admin de org A | Token A → Api | Cross-tenant write/read | Fuga/manipulación | Filtro global + re-verificación en handler + 404 | Batería A-no-ve-B dual-BD |
| Token envejecido | Usuario desactivado | BD vs token 15m | Retención de acceso | Acceso no autorizado | Resolución por BD por petición | Test desactivado con token vivo |
| Último admin | TenantAdmin | Api | Autodesactivación/despidos | Org sin admin (lockout) | Invariante de dominio → 422 | Tests dominio + Api |
| Contraseña temporal | Admin | Api → BD | Cuenta sin control del usuario | Secuestro posterior | `PasswordChangeRequired` + gate + revocación refresh al cambiar | Tests de gate y 204 |
| Refresh tras desactivación | Usuario desactivado | Api | Renovación de sesión | Persistencia de acceso | Revalidación membership en refresh; sin fallback a `User.TenantId` (F-02) | Test refresh desactivado |
| Email global en invitación | Admin de org A | Api → BD (índice único global) | Enumeración cross-tenant de emails / 500 por constraint | Fuga de existencia, disponibilidad | `409 EmailNotAvailable` unificado sin distinguir causa; constraint como árbitro (F-01) | Test dual-BD cross-org |
| Carrera de slug | Anónimo | Api → BD | Check-then-insert no atómico → 500 | Disponibilidad | Constraint único árbitro → `409 SlugTaken` (F-05/H13) | Test de carrera/violación de índice |
| Endpoint nuevo sin política | Cualquier autenticado | Pipeline de Api | Omisión de política = acceso por filtro del claim | Escalada silenciosa | Fallback policy deny-by-default (C-01/H6) | Test con endpoint testigo real (C-02) |
| Extracción masiva intra-tenant | TenantAdmin | Api | `pageSize` sin techo | Abuso de función, carga de BD | Techo 100 con clamp (F-06) | Test de cap |

## Privacidad y tratamiento de datos

- Emails: visibles solo a `TenantAdmin` de la misma organización; nunca en logs, ni `diff` de auditoría, ni push.
- Contraseñas: solo hash Argon2id; la temporal nunca se loguea ni persiste en claro; cambio obligatorio la sustituye en el primer login.
- `diff` de auditoría: solo metadatos (ip, user-agent, rol/estado anterior→nuevo), truncado a 2048 (límite de columna existente).

## Logging, auditoría y errores

- `AuditLog{tenant, actor, action, entity, diff, at}` para las 6 acciones nuevas vía pipeline MediatR (patrón `AuditingBehavior` de 002, extendido a comandos de tenancy).
- Errores RFC7807 localizados ES/EN; sin stack traces; `404` para ids ajenos; `403` genérico sin filtrar permisos existentes.

## Dependencias, secretos y configuración

- Sin dependencias nuevas (D7); license-check en verde por construcción.
- Configuración nueva: solo umbrales de rate-limit de provisioning/change-password (defaults en código, override por options); sin secretos nuevos.

## Compatibilidad, migración, despliegue y rollback

- Aditivo salvo retirada de `Users.TenantId` (sin producción con datos). Rollback = revert PR + restaurar BD desde backup dev; en CI dual-BD la migración se valida antes de merge.

## Estrategia de pruebas

- **Unitarias**: Domain (invariantes, VOs, eventos) ≥80%; Application (handlers, validadores, errores US-1…US-6).
- **Integración**: Api dual-BD (US-1…US-6); migración y constraints en Postgres+SQL Server.
- **Negativas/autorización**: Agent/Reporter vs `/users*`; desactivado con token vivo; autogestión; último admin; primer login bloqueado.
- **Seguridad estática**: convención `IgnoreQueryFilters`; guards de pureza de capas; paridad i18n de recursos.
- **Seguridad dinámica**: fuera de alcance de esta fase (registrado como `PENDING_DYNAMIC_TEST` para la auditoría; no cuenta como PASS).

## Requisitos OWASP

> **Contraste de capítulos (2026-12-11, security-architect)**: la numeración original de esta tabla usaba capítulos de ASVS 4.0.x. Corrección a nivel de capítulo para ASVS 5.0.0 (confianza alta): Autorización = **V7** (no V8: en 5.0.0 V8 es Cryptography), Sesiones = **V6** (no V7), Autenticación/credenciales = **V4** (no V6), Rate-limiting = **V5 DoS Resistance** (no V4 API), Validación = **V2** (correcto). Los **números de requisito exactos (Vx.y.z) quedan NEEDS_VERIFICATION** hasta el contraste con el artefacto oficial — la auditoría (AUD-01) solo cita los que confirme; ver `openspec/changes/identity-tenancy-rbac/asvs-id-mapping.md`.

| Requisito | Estándar/versión/ID | Componente | Criterio de aceptación |
|---|---|---|---|
| Control de acceso por política, negación por defecto | ASVS 5.0.0 — **V7 Authorization** (números de requisito: contrastar en auditoría) | Api policies + resolver | Tests 403 por rol; política sin endpoint = inaccesible |
| Aislamiento por tenant en lectura/escritura | ASVS 5.0.0 — **V7 Authorization** (nivel de recurso/objeto; el «V8/V4» original era 4.0) (contrastar) | EF + handlers | Batería A-no-ve-B dual-BD |
| Revocación efectiva de sesión | ASVS 5.0.0 — **V6 Session** (V6.3 termination / V6.4 tokens por contrastar) | Refresh revalidación + revocación al cambiar contraseña | Tests desactivado/cambio de contraseña |
| Validación de entrada | ASVS 5.0.0 — **V2 Validation and Business Logic** (V2.2 por contrastar) | FluentValidation + VOs | 400 con detalle localizado |
| Protección de credenciales | ASVS 5.0.0 — **V4 Authentication** (V4.1 Password Security / V4.4 Credential Storage / V4.5 Change por contrastar) | Argon2id + política de contraseña | Unit + integración de política |
| Rate limiting en operaciones sensibles | ASVS 5.0.0 — **V5 DoS Resistance** (V5.1 por contrastar; el «V4 API» original era 4.0) | Rate limiter existente reutilizado | Tests 429 con Retry-After |
| *(añadido por contraste)* Claves de firma JWT RS256 | ASVS 5.0.0 — **V8 Cryptography** (números por contrastar) | JwtTokenGenerator + config de secretos | Clave desde config/KeyVault, no en código |
| *(añadido por contraste)* Lógica de negocio / abuso de función | ASVS 5.0.0 — **V2.3 Business Logic Security** (números por contrastar) | Domain + Api | Invariante último admin, autogestión, anti-enumeración |
| *(añadido por contraste)* Auditoría de mutaciones | ASVS 5.0.0 — capítulo de logging/auditoría (**NEEDS_VERIFICATION** a nivel de capítulo) | AuditingBehavior / EfAuditLogger | 6 acciones con diff sin PII |

## Riesgos residuales y decisiones pendientes

- Rendimiento: resolución de permisos por BD por petición (aceptado; lookup indexado vía snapshot único H12; **caché prohibida por defecto** — si se introdujese, rompería la garantía de revocación inmediata y requeriría decisión humana + test de invalidación en `MemberDeactivated`/`MemberRoleChanged`).
- `Deactivated → Active` re-habilita con el mismo hash de contraseña temporal si nunca cambió: aceptable (sigue `PasswordChangeRequired`).
- Pruebas dinámicas (pentest/DAST) pendientes: registradas como `PENDING_DYNAMIC_TEST`, no sustituyen al análisis estático; no se declara cumplimiento ASVS por estática.
- **Decisiones que requieren aprobación humana → RESUELTAS (2026-12-10, aprobadas por el usuario)**:
  1. **F-04 Squatting de email en provisioning**: **aceptado como riesgo residual documentado**; mitigación prevista en 009 (verificación de email). Sugerencia aceptada: slugs reservados (`api`, `admin`, `www`, `mail`, `static`, `auth`, `support`, `help`, `app`).
  2. **F-03 Topología del rate-limit**: **requisito de despliegue documentado** — despliegues multi-instancia requieren Redis (o almacén compartido) para contadores globales; single-instance (MVP/compose) usa caché en memoria.
  3. **Check de credenciales comprometidas**: **registrado como deuda** para una spec futura (sin dependencia ni llamadas externas ahora).
  4. **F-08 Retención de IP/UA en AuditLog**: **alinear con la política RGPD de 004**; sin cambio en 003.
- **Estados de control explícitos**: `PENDING_DYNAMIC_TEST` (efectividad real de rate-limits con topología multi-instancia y proxy real; DAST sobre `/organizations` y `/users*`); `NOT_VERIFIABLE` (configuración CIS de SQL Server/PostgreSQL; cadena de suministro en build). Ninguno cuenta como PASS.
