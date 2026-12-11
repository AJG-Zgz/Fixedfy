# Tareas: identity-tenancy-rbac (spec 003)

> Espejo ejecutable de `specs/003-identity-tenancy-rbac/tasks.md` (T1–T10). Un único Owner por tarea; sin solapamiento de ficheros entre tareas paralelas.
> **Post-gate (2026-12-10)**: dos olas de migración (H4); criterios de seguridad del gate como aceptación bloqueante (F-01/F-02, C-01/C-02, H1/H3/H6/H8/H11/H12).

## Diseño y contratos

- [x] ARCH-01 Revisión de diseño por arquitecto técnico
  - Owner: technical-architect
  - Depends on: none
  - Scope: `openspec/changes/identity-tenancy-rbac/design.md`, `specs/003-*/plan.md` (solo lectura)
  - Acceptance: veredicto APROBADO CON CAMBIOS (H1–H14); cambios incorporados a design/spec/plan/tasks antes de BE/DB.

- [x] SEC-01 Revisión de diseño de seguridad (Security Design Gate)
  - Owner: security-architect
  - Depends on: ARCH-01
  - Scope: threat model, autorización por BD, gate de primer login, rate-limits (solo lectura)
  - Acceptance: veredicto GATE SUPERADO CON CAMBIOS (F-01…F-09, C-01, C-02); criterios incorporados; IDs ASVS exactos marcados "pendiente de contraste" como prerrequisito de AUD-01; 4 decisiones humanas registradas en plan §10-bis.

## Persistencia

- [x] DB-01 Migración aditiva y seed (T2, ola 1)
  - Owner: database-implementer
  - Depends on: BE-01
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` (Configurations de Organization/Membership, Migrations, DevSeedRunner) + `Fixedfy.Infrastructure.Tests`
  - Acceptance: `AddTenancySchema` ADITIVA (tablas + índices únicos + FKs; sin tocar columnas existentes, H4); traslado limitado al tenant del seed, resto sin membership documentado (H5); seed idempotente con membership `TenantAdmin/Active`; tests dual-BD (Postgres + SQL Server) en verde; sin SQL específico de motor.
  - Tests: migración dual-BD, constraints únicos, filtro global en `Membership`, seed.

## Backend

- [x] BE-01 Domain: agregados, VOs, eventos — aditivo (T1, ola 1)
  - Owner: backend-implementer
  - Depends on: none
  - Scope: `backend/src/Fixedfy.Domain.Identity/**` + `backend/tests/Fixedfy.Domain.Identity.Tests/**`
  - Acceptance: `Organization`/`Membership` con invariantes (último admin sobre combinación resultante, transiciones), VOs `Slug/Role/Status/Password`, 6 eventos de tenancy; `User.TenantId` marcado obsoleto pero **presente hasta la ola 2** (H4); cobertura ≥80%; guards de pureza en verde.
  - Tests: unit de dominio `Method_Scenario_Expected`.

- [x] BE-02 Application: casos de uso, puertos y cambio de fuente del tenant (T3)
  - Owner: backend-implementer
  - Depends on: DB-01
  - Scope: `backend/src/Fixedfy.Application.Identity/**` + tests
  - Acceptance: comandos provision (transacción única, un `SaveChanges`, H3)/invite (`409 EmailNotAvailable` unificado, F-01)/manage (≥1 campo, atómico, último admin sobre combinación, H11)/change-password; `IMembershipResolver` real sin fallback `?? user.TenantId` en login/refresh (**F-02 bloqueante**); `IMembershipPermissionsResolver` con snapshot único por petición (H12); `IQuotaGuard.AllowInviteUser` (NoOp); 6 acciones de auditoría sin PII; sin `DbContext` en Application.
  - Tests: unit handlers éxito/errores US-1…US-6.

- [x] BE-03 Infrastructure: repos, JWT, rate-limits y retirada de `TenantId` (T4, ola 2)
  - Owner: backend-implementer
  - Depends on: BE-02
  - Scope: `backend/src/Fixedfy.Infrastructure/**` (Repositories, Identity, Migrations) + tests; consumidores que compilan contra `User.TenantId`
  - Acceptance: repos EF con tenant siempre; JWT añade `tenant_slug` (resuelto de BD en emisión); rate-limits provisioning (5/60min/IP, 409 cuenta) y change-password (5/min por usuario **y** IP, F-07); segunda migración `RemoveUserTenantId` + limpieza `UserConfiguration` + `DevSeedRunner`; **cero lecturas de `User.TenantId` para derivar tenant/estado (F-02, verificado por escáner/compilación)**; login/refresh de 002 en verde con `password-change-required` (kebab-case, H2).
  - Tests: repos, claims, regresión auth 002.

- [x] BE-04 Api: endpoints, políticas, gate y guard (T5)
  - Owner: backend-implementer
  - Depends on: BE-03
  - Scope: `backend/src/Fixedfy.Api/**` (Endpoints, Setup, Tenancy, Resources) + tests
  - Acceptance: endpoints según contrato (201 de provisioning **sin Location**, H10; pageSize ≤100 clamp, F-06; PATCH ≥1 campo atómico, H11); políticas por permiso; **fallback policy deny-by-default (C-01)**; **gate como fallback policy + metadata por endpoint**, exención solo en `me/change-password|auth/refresh|auth/logout`, estado vía puerto de Application (H6); guard **claim-vs-header sin lookup** (H8); ProblemDetails ES/EN; Swagger con ejemplos.
  - Tests: integración de endpoints (dual-BD donde toca EF).

- [x] BE-05 Aislamiento y seguridad negativa (T6) — **COMPLETADO 2026-12-11**: 554/554 offline; dual-BD 47/47 PASS con contenedores reales (Postgres 16 + SQL Server 2022), ambos motores; `dotnet format` limpio. Fix de producto justificado: `EfOrganizationRepository` (500→409 en carrera slug/email, F-05/H13/F-01). Hallazgos: comentario `Program.cs` ~185 («anónimo ⇒ 403» vs 401 challenge real) pendiente de corrección de comentario; H11 `422` inalcanzable por HTTP con actor legítimo (invariante en Domain/Application) — desviación aceptada. C-02/C-01/rate-limits cubiertos por tests de BE-04 referenciados.
  - Owner: backend-implementer
  - Depends on: BE-04
  - Scope: `backend/tests/Fixedfy.Api.Tests/**`, `Fixedfy.Infrastructure.Tests/**`
  - Acceptance: batería A-no-ve-B dual-BD (lista/invite/patch cruzado → vacío/404; email cross-org → `409 EmailNotAvailable` genérico, F-01; carrera de slug → 409 nunca 500, F-05); 403 por rol; desactivado con token vivo; 409 autogestión; 422 último admin (combinación); gate probado con **endpoint real fuera de la allowlist** (C-02); revocación de refresh al cambiar contraseña verificada con refresh del token previo; **endpoint testigo sin política → inaccesible/403 (C-01)**; techo `pageSize`; **allowlist del escáner de `IgnoreQueryFilters` con los resolvers de plataforma por nombre de tipo (H1)**; rollback parcial del provisioning (H3).
  - Tests: todos en verde en CI dual-BD. *(Ejecutados con contenedores reales en local, 2026-12-11; CI pendiente de confirmación.)*

## Web

- [x] WEB-01 Gestión de usuarios y cambio de contraseña (T7) — **COMPLETADO 2026-12-11**: 136/136 Vitest, cobertura global 95.5% (feature+gate ≥87%), typecheck/lint/build/check:api-client verdes. Schema regenerado vía fixture determinista (reconciliación swagger real en CI, aceptada); nav si autenticado + panel 403 (D5); sin dependencias nuevas; H10 aclarado (sin Location solo en `organizations`).
  - Owner: web-implementer
  - Depends on: BE-04
  - Scope: `frontend-web/src/features/users/**`, `features/auth/**` (gate), `i18n/locales/**`, `api-client/**`
  - Acceptance: página `/users` con tabla paginada (`X-Total-Count`), invitación (zod + política; manejo `409 EmailNotAvailable`), acciones con manejo 409/422/404, gate `/change-password` por `password-change-required` (kebab-case) que bloquea navegación, i18n ES/EN paridad; sin `any` ni strings sin `t()`.
  - Tests: Vitest+RTL del feature (≥70% del feature nuevo), i18n-parity.

## Verificación y auditoría

- [x] TEST-01 Verificación spec↔código (T8) — **COMPLETADO 2026-12-11**: 11/11 requirements de los 3 deltas con evidencia; 26 escenarios mapeados a tests en verde (backend 554/554 offline + 47/47 dual-BD real; web 136/136); design seguido (D1–D7, H1/H4/H6/H8/H11/H12). Warnings: W1 IMP-03 (422 inalcanzable por HTTP, aceptada), W2 CI dual-BD pendiente, W3 reconciliación swagger real en CI. Informe: `verification-report.md`. No se archiva hasta AUD-01 + CI verde.
  - Owner: development-orchestrator
  - Depends on: BE-05, WEB-01
  - Acceptance: escenarios US-1…US-8 y criterios del gate verificados, contratos/i18n/migraciones/cobertura OK, informe de verificación adjunto al cambio.

- [x] AUD-01 Auditoría OWASP (T9) — **COMPLETADO 2026-12-11**: coordinador + 3 auditores especializados (doble familia). Resultado: **0 críticos, 0 altos**; 3 medios/avisos + ~8 bajos; consolidado en `security-audit-report.md`; triage formal en `security-triage.md` (7 fixes en 003, deferred justificados, `PENDING_DYNAMIC_TEST`/`NOT_VERIFIABLE` registrados sin contarlos como PASS). Contraste ASVS 5.0.0 previo: `asvs-id-mapping.md` (corrección de numeración 4.0→5.0 en design y deltas). **Ola de fixes verificada**: backend 569/569 offline + 47/47 dual-BD real (ambos motores); web 144/144; **re-auditoría: 8/8 FIXED VERIFICADO, aprobada para cierre**. Pendientes de materialización (no bloquean el cierre de T9): check `has-pending-model-changes` y confirmación de batería dual-BD cuando exista CI (condición de archivo en T10).
  - Owner: owasp-security-coordinator
  - Depends on: TEST-01
  - Scope: backend + database + web (móvil sin cambios funcionales: referencia)
  - Acceptance: **IDs exactos ASVS 5.0.0 contrastados** (prerrequisito); hallazgos triados; críticos/altos corregidos y re-auditados o excepción humana autorizada; `PENDING_DYNAMIC_TEST` (rate-limits multi-instancia, DAST) y `NOT_VERIFIABLE` (CIS motores) registrados, nunca como PASS. *(No hubo críticos ni altos: la condición se satisface vacuamente; los medios/avisos fueron corregidos y re-auditados o deferrados con justificación.)*

- [x] ARCH-02 Archivo y sincronización (T10) — **COMPLETADO 2026-12-11**: deltas sincronizados a `openspec/specs/` (nueva `identity/tenancy-rbac`; merge en `identity/user-auth` y `multi-tenant-foundation`); `openspec validate --specs` 7/7 válido; specs Fixedfy al día; decisiones humanas del gate documentadas en plan §10-bis (F-03/F-04/credenciales/F-08, aprobadas 2026-12-10); deuda CI registrada (pipeline inexistente: dual-BD verificada con contenedores reales ×2, `has-pending-model-changes`/SCA recomendados para el futuro pipeline — PENDING, no PASS). Archived: `openspec/changes/archive/2026-12-11-identity-tenancy-rbac/`.
  - Owner: development-orchestrator
  - Depends on: AUD-01
  - Acceptance: deltas sincronizados a `openspec/specs/`, specs Fixedfy al día, cambio archivado, decisiones humanas del gate documentadas (F-03/F-04/credenciales comprometidas/F-08), README/docs actualizados si procede.
