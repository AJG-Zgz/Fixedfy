# Tasks 005: Ticketing — Taxonomía configurable

> Spec: `specs/005-ticketing-taxonomy/spec.md` · Plan: `specs/005-ticketing-taxonomy/plan.md`
> Marca `[x]` solo con test en verde. Un único Owner por tarea. PR pequeño con `Closes specs/005`.
> Dependencia global: 003 fusionada (fallback policy, políticas por permiso, auditoría, `TenantModelConvention` operativos) · 004 archivada (gates de 2FA heredados por las políticas).
> Sin solapamiento de ficheros entre tareas paralelas: T1 y T2 son secuenciales (T2 consume el Domain de T1).

## Backend

- [x] **T1 — Domain: proyectos del contexto, agregados y reglas** — Owner: `backend-implementer` — Depends: none — ✅ **COMPLETADO 2026-12-16** (67/67 tests nuevos en verde; cobertura 88.9% líneas / 91.7% ramas (coverlet); build 0 warnings; format limpio; regresión: Domain 22, Identity 165, Application.Identity 205, Application 7, Infrastructure 262 (offline), Api 247 (offline); commit `ab17050`)
  - Paths: `backend/src/Fixedfy.Domain.Ticketing/` (nuevo, patrón csproj de `Fixedfy.Domain.Identity` con referencia a `Fixedfy.Domain`) + `backend/tests/Fixedfy.Domain.Ticketing.Tests/` (nuevo) + `Fixedfy.sln`.
  - Resultado: raíces `Category` y `Priority` (sin hijas; solo mutación por métodos de la raíz) con `Create/Rename/SetDescription/SetSortOrder/Deactivate/Reactivate` y `UpdatedAt`; VOs `CategoryId`, `PriorityId`, `OrganizationId` (propio de Ticketing — los contextos no se referencian; conversión por Guid en Application), `TaxonomyName` (1..100, trim, `NameKey` normalizado invariant), `TaxonomyDescription` (≤500), `SortOrder` (1..100); eventos `CategoryCreated/Updated`, `PriorityCreated/Updated`; `TaxonomyDefaults` (D5: 5 categorías, 4 prioridades con orden); `TaxonomyRules.EnsureWithinLimit(conteo resultante)` → `Taxonomy.LimitExceeded`.
  - Decisiones del implementador aceptadas por el orquestador: `OrganizationId` duplicado en Ticketing (prohibición de referencia a Identity); límite evaluado sobre conteo **resultante** (la entrada nº 201 falla, US-3); Deactivate/Reactivate idempotentes (sin evento ni UpdatedAt si no cambia); errores de forma por recurso (`Category.InvalidName` etc.) siguiendo el patrón de 003, unicidad para Application; `coverlet.collector` 6.0.0 añadido al proyecto de tests (versión ya presente en el repo).
  - Aceptación: unit tests `Method_Scenario_Expected` de invariantes y VOs; cobertura ≥80%; build 0 warnings; `dotnet format` limpio. ✔
- [ ] **T2 — Application: puertos, comandos de semilla y CRUD** — Owner: `backend-implementer` — Depends: T1
  - Paths: `backend/src/Fixedfy.Application.Ticketing/` (nuevo, patrón csproj de `Fixedfy.Application.Identity`) + `backend/tests/Fixedfy.Application.Ticketing.Tests/`.
  - Resultado: puertos `ICategoryRepository`/`IPriorityRepository` (get/contar/añadir en la raíz, sin detalles EF) + puertos solo-lectura de conteo para el límite; queries `ListCategories`/`ListPriorities` (con **semilla perezosa todo-o-nada**: si el tenant no tiene ninguna, crea los `TaxonomyDefaults` en la misma transacción y relee, idempotente ante carrera por índice único — D3); comandos `CreateCategory`, `UpdateCategory`, `CreatePriority`, `UpdatePriority`; `TenantId` **siempre** de `ITenantContext` (nunca del cliente, §15); validadores FluentValidation por comando; eventos emitidos por la raíz; resultados de error tipados (`DuplicateName`, `NotFound`, `TaxonomyLimitExceeded`) sin exponer existencia cross-tenant (`NotFound` uniforme en update).
  - Aceptación: unit tests de handlers (éxito y errores US-1…US-4, semilla todo-o-nada, doble GET idempotente con repo en memoria); sin `DbContext` en Application; sin tipos de Identity/Billing.
- [ ] **T3 — Persistence: configuraciones y migración `AddTicketingTaxonomy`** — Owner: `database-implementer` — Depends: T2 (necesita los puertos/entidades estables; interfaces de repo implementadas aquí)
  - Paths: `backend/src/Fixedfy.Infrastructure/Persistence/` (Configurations `CategoryConfiguration`, `PriorityConfiguration`, repos `EfCategoryRepository`/`EfPriorityRepository`, `FixedfyDbContext` DbSets) + `backend/src/Fixedfy.Infrastructure/Migrations/` + tests `Fixedfy.Infrastructure.Tests`.
  - Resultado: configuraciones EF con `NameKey` e índice único `(OrganizationId, NameKey)` por tabla, `OrganizationId` NOT NULL que activa `TenantModelConvention` (filtro global + índice), `SortOrder`/`Description` según entidad, timestamps `DateTimeOffset`; migración **aditiva** `AddTicketingTaxonomy`; implementación de los repos de T2 respetando filtros (sin `IgnoreQueryFilters`).
  - Aceptación: tests dual-BD (Postgres + SQL Server) de migración, índice único y filtro de tenant; sin SQL específico de motor; `dotnet ef` deriva "No changes" tras aplicar; seed dev sin cambios.
- [ ] **T4 — Api: endpoints, ProblemDetails, Swagger, integración y seguridad negativa** — Owner: `backend-implementer` — Depends: T3
  - Paths: `backend/src/Fixedfy.Api/` (Endpoints `CategoryEndpoints`/`PriorityEndpoints`, Resources `TicketingTexts`, Setup/OpenApi) + `backend/tests/Fixedfy.Api.Tests/`.
  - Resultado: endpoints finos de spec §5 (201+Location en POST, PATCH parcial con 400 en cuerpo vacío, 404 uniforme cross-tenant); políticas: lectura → `AuthenticatedPolicy`, mutaciones → `Tenant:Configure` (gates de 003/004 heredados sin cambios); ProblemDetails ES/EN (`CategoryDuplicateName`, `PriorityDuplicateName`, `TaxonomyLimitExceeded`, `CategoryNotFound`, `PriorityNotFound`) con 409/422 enrutados como el resto del negocio; auditoría de mutaciones y semilla (`TaxonomySeeded`, `CategoryCreated/Updated`, `PriorityCreated/Updated`) por el pipeline existente; Swagger con ejemplos; **regeneración de `swagger.json`** entregada para T5.
  - Aceptación: integración completa US-1…US-4 en dual-BD (Postgres + SQL Server); **aislamiento**: tenant A no ve entradas de B y `PATCH` cross-tenant → `404`; 403 sin `Tenant:Configure`; semilla idempotente ante doble GET; regresión 002/003/004 en verde; `dotnet format` limpio.

## Web

- [ ] **T5 — Web: pantalla de administración de taxonomía** — Owner: `web-implementer` — Depends: T4 (contrato + swagger.json estables)
  - Paths: `frontend-web/src/features/taxonomy/` (nuevo), ruta de settings, `frontend-web/src/api-client/` (regenerado), `frontend-web/src/i18n/` (`taxonomy.*` ES+EN).
  - Resultado: pantalla Configuración → Taxonomía (solo TenantAdmin) con listas de categorías y prioridades: crear, editar (nombre/descripción/orden), desactivar/reactivar con confirmación accesible; React Query keys `['categories', tenant]`/`['priorities', tenant]` con invalidación; cliente generado desde el swagger.json de T4 (sin `fetch` suelto ni `any`); estilos con tokens del design system (004); a11y AA.
  - Aceptación: Vitest + RTL (render, crear, editar, desactivar, errores 409/422 mapeados con `t()`); paridad i18n ES/EN en test; lint/format limpios.

## Verificación y cierre

- [ ] **T6 — Verificación spec↔código** — Owner: orquestador (skill `openspec-verify-change`) — Depends: T5
  - Aceptación: todos los requirements/escenarios del delta satisfechos o desviaciones registradas con triage; tareas marcadas con evidencia.
- [ ] **T7 — Cierre de cambio (sync + archivo)** — Owner: orquestador — Depends: T6
  - Aceptación: hallazgos con triage (ACCEPTED/DEFERRED/REJECTED/FALSE_POSITIVE/NEEDS_INVESTIGATION justificado); specs sincronizadas; archivo OpenSpec si todo está en verde. La auditoría OWASP de **puerta de fase** (owasp-security-coordinator, ámbito Fase 2) se ejecuta al cerrar 006–008 junto a esta spec, según roadmap §2.4.
