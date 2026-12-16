# Tasks 006: Ticketing — Creación de incidencias

> Spec: `specs/006-ticketing-create-incident/spec.md` · Plan: `specs/006-ticketing-create-incident/plan.md`
> Marca `[x]` solo con test en verde. Un único Owner por tarea. PR pequeño con `Closes specs/006`.
> Dependencia global: 005 fusionada (taxonomía operativa, swagger kebab, api-client, permisos `Incident:*` del catálogo de 003).
> Sin solapamiento de ficheros: T1→T2 secuenciales (contrato de agregados); T3 (BD) tras T2; T4 (Api) tras T3; T5 (web) y T6 (móvil) tras T4 y T8.

## Backend

- [x] **T1 — Domain: agregado `Incident`, contador de referencia y evento** — Owner: `backend-implementer` — Depends: none — ✅ **COMPLETADO 2026-12-16** (122/122 Domain.Ticketing (54 nuevos + 68 de 005 sin regresión); suite offline completa **1.196/1.196**; build 0 warnings; format limpio; commit `544aff6`)
  - Paths: `backend/src/Fixedfy.Domain.Ticketing/` (Incident.cs, Events/IncidentEvents.cs, VOs `IncidentId/Reference/IncidentTitle/IncidentDescription/IncidentStatus/ActorId`) + tests.
  - Resultado: `Incident.Create(organizationId, reference, title, descriptionMarkdown, categoryId, priorityId, actorId, clock)` (string reference revalidado como invariante, patrón Category.Create de 005) → `Result<Incident>` estado `Open` + evento exacto `IncidentCreated`; `Reference.Create/Next(counterValue)` (`INC-NNNNNN`, ≥6 dígitos, máx. 10 con guard `CounterOverflow` defensivo; trim + mayúsculas invariantes); `IncidentStatus` solo `Open` (D5, diseñado para extenderse en 007); `IncidentDescription` sin trim (Markdown — espacios significativos); `ActorId` Guid opaco sin Identity; **sin ReferenceCounter ni mutaciones de estado** (T3/persistencia; 007).
  - Decisiones del implementador aceptadas por el orquestador: `Create` acepta string (T2 pasará `Reference.Next(counter).Value`); eventos en `IncidentEvents.cs` separado de taxonomía; sin `ReferenceRules` (consts en el VO); errores `Incident.InvalidReference/Title/Description` envolviendo VOs.
  - Aceptación: unit ≥80% del código nuevo (VOs totalmente ejercitados; VOs guid sin test propio por patrón de 005 — igual que 005); build 0 warnings; format limpio. ✔
  - Contrato a T2: `Create(...)` y `Reference.Next(int)` según firma del informe; códigos de Domain `Reference.*`, `IncidentTitle.*`, `IncidentDescription.*`, `Incident.Invalid*`.
- [x] **T2 — Application: casos de uso Create/List/Get con guardas** — Owner: `backend-implementer` — Depends: T1 — ✅ **COMPLETADO 2026-12-16** (154/154 tests nuevos; cobertura ≥80% en todo el código nuevo (93,1% handler, 100% validadores/queries/behavior); build 0 warnings; format limpio; commit `171ef12` → rebaseado a `ead2a31` sobre `main` 5197185)
  - Paths: `backend/src/Fixedfy.Application.Ticketing/` (IncidentErrors, Ports `IIncidentRepository`/`IReferenceCounter`/`IUserDirectory`/`IIncidentReadEnricher`/`IIncidentAuditLogger`, Commands/CreateIncidentCommand, Queries/ListIncidents+GetIncident+ReadModels, Behaviors/IncidentAuditingBehavior) + tests (IncidentFakes, Create 26, List 12, Get 5, Behavior 5, Validators 18).
  - Resultado: orden de guardas forma (Incident.Create con referencia provisional de LECTURA del contador, instancia descartada) → taxonomía (repos de 005; null **o inactiva** → `Incident.InvalidCategory/InvalidPriority` uniforme sin oráculo) → **cuota** (`IQuotaGuard.AllowCreateTicket` → `QuotaExceededException`; nada toca el contador si falla) → contador atómico `TryIncrementAsync` (número reservado; `Reference.Next(reservado-1)`) + insert con **3 intentos TOTALES** (conflicto de contador o índice único comparten presupuesto) → `Incident.ReferenceConflict` (500); `ListIncidents` (defaults 1/20, page ≥1, pageSize 1..100, CreatedAt DESC + desempate Reference DESC; sin descripción en items) + `Total` para `X-Total-Count`; `GetIncident` 404 uniforme; behavior de auditoría propio (`IncidentCreated`/`IncidentCreateFailed`) con diff sin descripción ni emails; `IUserDirectory.GetEmailAsync(userId, organizationId)` (filtrado por org, §15).
  - Decisiones del implementador aceptadas por el orquestador: semántica de `TryIncrementAsync` (devuelve el número reservado, doc en puerto); **`IUserDirectory` con `(userId, organizationId)`** (seguridad cross-tenant); enriquecimiento mínimo por puerto único `EnrichAsync` (3 diccionarios; ids no resueltos → cadena vacía); reintentos como presupuesto total compartido.
  - Limitación esperada y registrada: `Api.Tests` offline queda roto (258 fails, única causa DI: handlers no construibles sin los puertos) hasta que T3 registre los 5 servicios — verificado contra línea base pre-T2 con stash (309/309). Cerrado por T3. ✔
  - Contrato entregado a T3 (firmas exactas de puertos + excepción `ReferenceConflictException`) y a T4 (mapeos 422/404/400/500/403, `X-Total-Count` desde `IncidentPage.Total`, DI de 5 puertos + `IncidentAuditingBehavior<,>`).
- [ ] **T3 — Persistence: repos, contador atómico, joins de enriquecimiento y migración `AddIncidents`** — Owner: `database-implementer` — Depends: T2
  - Paths: `backend/src/Fixedfy.Infrastructure/Persistence/` (Configurations `IncidentConfiguration`/`ReferenceCounterConfiguration`, repos con filtros, implementación del contador con `UPDATE` condicional verificando filas afectadas + patrón de versión, projection de `created-by-email` sobre `Users`, implementación de `IUserDirectory`) + Migrations + tests dual-BD.
  - Resultado: tablas `Incidents` (+ unique `(OrganizationId, Reference)`, índice `(OrganizationId, CreatedAt)`) y `ReferenceCounters`; convención de tenant activa; sin FK a taxonomía/identity; **test de concurrencia del contador en Postgres y SQL Server** (creaciones paralelas → referencias consecutivas sin duplicados).
  - Aceptación: dual-BD real de migración + unique + contador; sin SQL de motor; deriva "No changes"; suite offline en verde.
- [ ] **T4 — Api: endpoints, ProblemDetails, Swagger, cuota e integración** — Owner: `backend-implementer` — Depends: T3
  - Paths: `backend/src/Fixedfy.Api/` (Endpoints `IncidentEndpoints`, Contracts, Resources `IncidentTexts`, TenancyProblemWriter, OpenApi) + tests `FixedfyApi.Tests`.
  - Resultado: `POST` (201+Location, políticas `Incident:Create`), `GET` lista (200+`X-Total-Count`, paginación validada, `Incident:View`), `GET {id}` (404 uniforme); mapeos 422 `InvalidCategory/InvalidPriority`, 404 `IncidentNotFound`, 403 `QuotaExceeded` (mapeo existente verificado con provider denegante en test); swagger kebab + operationIds camel + test guardián de naming (patrón FIX-01 de 005); auditoría `IncidentCreated` por el pipeline de Ticketing.
  - Aceptación: integración dual-BD US-1…US-3 (incl. concurrencia y cuota); aislamiento y permisos probados; regresión completa offline en verde; format limpio.

## Web y móvil

- [ ] **T5 — Web: formulario, lista paginada y detalle read-only** — Owner: `web-implementer` — Depends: T4
  - Paths: `frontend-web/src/features/incidents/` (nuevo), nav, api-client regenerado, `i18n` (`incident.*`), tests.
  - Resultado: spec §6 (D2 texto plano seguro, D3 board compartido, D7 detalle read-only, selectores de taxonomía solo activos vía feature 005).
  - Aceptación: Vitest+RTL ≥70% del feature; paridad i18n; lint/build/typecheck limpios; sin `fetch`/`any`.
- [ ] **T6 — Mobile: crear + lista + detalle (online)** — Owner: `mobile-implementer` — Depends: T4
  - Paths: `mobile/src/features/ticketing/` (nuevo), `mobile/app/(tabs)/` + `app/tickets/[id].tsx`, api-client móvil regenerado, `src/i18n`, tests Jest.
  - Resultado: spec §7 (D4 online, sin outbox; `session-store` intacto; descripción texto plano).
  - Aceptación: Jest del patrón existente en verde; paridad i18n; lint/tsc limpios; navegación tipada.
- [ ] **T7 — Verificación spec↔código** — Owner: orquestador (`openspec-verify-change`) — Depends: T6
  - Aceptación: requirements/escenarios del delta satisfechos o con triage; tareas con evidencia.
- [ ] **T8 — Deuda de 005: reconciliación de fixtures y operationIds (H-03/H-05a/b)** — Owner: `backend-implementer` — Depends: T4 — ✏️ **ejecutar en paralelo con T5/T6 pero ANTES de la regeneración de api-client de T5/T6**
  - Paths: `backend/src/Fixedfy.Api/` (solo `.WithName` camel de 002–004 + `Location`/401 si se uniforma 003 — decisión del orquestador en esta tarea) + `frontend-web/fixtures/swagger.sample.json` + `mobile/fixtures/swagger.sample.json` + test guardián ampliado.
  - Resultado: operationIds camel en TODO el doc vivo (`authLogin`, `listUsers`, `listOrganizations`, …), fixtures web/móvil idénticos y regenerados, `check:api-client` web y móvil en verde.
  - Aceptación: suites backend en verde; clientes regenerados sin ediciones manuales.
- [ ] **T9 — Cierre (triage + sync + archivo)** — Owner: orquestador — Depends: T7
  - Aceptación: triage de hallazgos; auditoría OWASP de puerta de fase (owasp-security-coordinator, ámbito Fase 2) tras fusionar 006–008 según roadmap §2.4; sync de specs y archivo solo con criterios verdes.
