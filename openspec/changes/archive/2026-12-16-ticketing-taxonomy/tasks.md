# Tareas: ticketing-taxonomy (spec 005)

> Espejo ejecutable de `specs/005-ticketing-taxonomy/tasks.md` (T1–T7). Un único Owner por tarea; sin solapamiento de ficheros entre tareas paralelas.
> Marca `[x]` solo con test en verde (incluida dual-BD y aislamiento de tenant donde toca).

## Backend

- [x] T1 Domain: proyectos del contexto, agregados `Category`/`Priority`, VOs, eventos, `TaxonomyDefaults` y reglas (D1/D2/D5) *(completado 2026-12-16: 67/67 tests; cobertura 88.9%/91.7%; 0 warnings; format limpio; decisiones aceptadas: OrganizationId propio de Ticketing, límite sobre conteo resultante, Deactivate/Reactivate idempotentes, coverlet 6.0.0 ya presente en repo; commit `ab17050`)*
  - Owner: backend-implementer
  - Depends on: none
  - Scope: `backend/src/Fixedfy.Domain.Ticketing/**` (nuevo) + `backend/tests/Fixedfy.Domain.Ticketing.Tests/**` + `Fixedfy.sln`
  - Acceptance: invariantes y VOs con unit ≥80%; build 0 warnings; format limpio. ✔
  - Tests: unit `Method_Scenario_Expected` (crear/renombrar/desactivar/reactivar, `NameKey`, `SortOrder`, límite 200). ✔

- [x] T2 Application: puertos de repos, queries con semilla perezosa, comandos CRUD y validadores (D3) *(completado 2026-12-16: 88/88; cobertura 94.8%/81.5%; build 0/0; regresión 1.063 en verde; decisiones aceptadas: puerto de auditoría propio ITaxonomyAuditLogger sobre AuditLogs, TenantId solo de ITenantContext, autorización en políticas de Api con condición de cableado y test 403 en T4; commit `b6b477c`)*
  - Owner: backend-implementer
  - Depends on: T1
  - Scope: `backend/src/Fixedfy.Application.Ticketing/**` (nuevo) + tests
  - Acceptance: handlers con `TenantId` desde `ITenantContext`; sin DbContext/Identity/Billing; errores tipados (`DuplicateName`, `NotFound` uniforme, `TaxonomyLimitExceeded`); semilla todo-o-nada idempotente con repo en memoria. ✔
  - Tests: unit de handlers y validadores (éxito/errores US-1…US-4). ✔

- [x] T3 Persistence: configuraciones EF, repos, migración aditiva `AddTicketingTaxonomy` *(completado 2026-12-16: offline Infra 278/278; dual-BD REAL 24/24 (Postgres 16 + SQL Server 2022) — sin PENDING_DYNAMIC_TEST; "No changes" en deriva; decisiones aceptadas: timestamp manual, translator conservador re-lanza original ante señal mixta; commit `0cd8b4f`)*
  - Owner: database-implementer
  - Depends on: T2
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` + Migrations + `Fixedfy.Infrastructure.Tests`
  - Acceptance: índice único `(OrganizationId, NameKey)`; convención de tenant activa por `OrganizationId`; sin SQL de motor; deriva "No changes"; seed dev sin cambios. ✔
  - Tests: dual-BD (Postgres + SQL Server) de migración, unique y filtro global. ✔ (24/24 real)

- [x] T4 Api: endpoints, políticas (`Authenticated` lectura / `Tenant:Configure` mutación), ProblemDetails ES/EN, Swagger, integración y seguridad negativa *(completado 2026-12-16: dual-BD REAL 8/8; Api.Tests 283/283 offline (247+36); regresión completa verde; captura de conflicto en endpoints → 409 RATIFICADA; commit `80d2570`)*
  - Owner: backend-implementer
  - Depends on: T3
  - Scope: `backend/src/Fixedfy.Api/**` + `backend/tests/FixedfyApi.Tests/**` + regeneración de `swagger.json`
  - Acceptance: US-1…US-4 dual-BD; aislamiento A-no-ve-B y `PATCH` cross-tenant → 404; 403 sin permiso; gates heredados intactos; auditoría de mutaciones/semilla; regresión 002/003/004 en verde; format limpio. ✔
  - Tests: integración dual-BD + negativos. ✔ (8/8 real)

## Web

- [x] T5 Web: pantalla Configuración → Taxonomía (features/taxonomy), api-client regenerado, i18n ES/EN *(completado 2026-12-16: 449/449 tests (33 nuevos), feature ≥70% en todos los módulos; lint/build/typecheck limpios; D-T5-1 gate de UI por sondeo GET /users RATIFICADO; D-T5-2 api-client desde fixture determinista RATIFICADO — hallazgo H-01 swagger naming ≠ runtime; commits `e59ca3e`+`94850ef`)*
  - Owner: web-implementer
  - Depends on: T4
  - Scope: `frontend-web/src/features/taxonomy/**`, `api-client/**` (regenerado), `i18n/**` (`taxonomy.*`)
  - Acceptance: CRUD + desactivar/reactivar accesibles (AA); React Query con invalidación; sin `fetch` suelto ni `any`; paridad i18n en test; lint/format limpios. ✔
  - Tests: Vitest + RTL ≥70% del feature (render, crear, editar, desactivar, errores 409/422 con `t()`). ✔
  - Hallazgo H-01 (para corrección antes de T6): el documento swagger vivo declara schemas camelCase mientras el runtime serializa kebab-case — el filtro de ejemplos de T4 no aplica a las claves kebab; camino `FIXEDFY_SWAGGER_URL` produce cliente incompatible. FIX-01 asignado a backend-implementer.

## Verificación y cierre

- [x] FIX-01 Swagger doc kebab = runtime (H-01) *(completado 2026-12-16: Api.Tests 309/309 (26 guardián); format limpio; commit `8caff92`; H-05a/H-05b DEFERRED a 006/015)*
  - Owner: backend-implementer
  - Depends on: T5
  - Acceptance: swagger vivo property a property con runtime (22-caso theory), ejemplos kebab, Location/401 en taxonomía, operationIds camel taxonomía. ✔

- [x] T6 Verificación spec↔código (`openspec-verify-change`) *(completado 2026-12-16: 4/4 requisitos, 13/13 escenarios; 0 críticos; H-04 warning PENDING_DYNAMIC_TEST; informe en `verification-report.md`; veredicto Ready for archive con condición)*
  - Owner: orquestador
  - Depends on: T5
  - Acceptance: requirements/escenarios del delta satisfechos o desviaciones con triage. ✔

- [x] T7 Cierre: triage de hallazgos, sync de specs y archivo *(completado 2026-12-16: H-01 FIXED, H-02 ACCEPTED, H-03/H-05a/H-05b DEFERRED a 006/015, H-06 SUGGESTION, H-04 PASS tras E2E real; sync `openspec/specs/ticketing-taxonomy/`; archivo `2026-12-16-ticketing-taxonomy`; auditoría OWASP de fase pendiente tras 006–008)*
  - Owner: orquestador
  - Depends on: T6
  - Acceptance: hallazgos con triage justificado; specs sincronizadas; archivo solo con criterios verdes. ✔
