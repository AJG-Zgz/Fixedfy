# Tasks 007: Ticketing — Ciclo de vida de la incidencia

> Spec: `specs/007-ticketing-lifecycle/spec.md` · Plan: `specs/007-ticketing-lifecycle/plan.md`
> Marca `[x]` solo con test en verde. Un único Owner por tarea. PR pequeña con `Closes specs/007`.
> Dependencia global: 006 fusionada (Incident/taxonomía/contador/auditoría/api-client canónicos operativos).

## Backend

- [x] **T1 — Domain: máquina de estados, comentarios y asignación** — Owner: `backend-implementer` — Depends: none
  - ✅ **Evidencia** (commit `ea07945`): 10 ficheros (4 modificados + 6 nuevos) solo en Domain.Ticketing y sus tests; `dotnet build` solución 0 warnings; `dotnet test` **195/195 verde** (regresión 005/006 incl.); `dotnet format` limpio; cobertura código nuevo 98–100% (clase Incident 98,95%, IncidentComment 91,67% — hueco único: ctor privado EF no ejecutable; paquete Ticketing 90,66% líneas ≥80%). Ratificado: sin oráculo de rol (mismo código `InvalidTransition`; la matriz D2 con `403` para Reporter se aplica en Application/T2 con el snapshot de membership); máquina D5 exacta (4 aristas, `Closed` terminal, sin `InProgress→Open` — v1.1); asignación sin restricción de estado (no declarada en spec — v1.1); errores de body propagan VO `CommentBody.*`.
  - Paths: `backend/src/Fixedfy.Domain.Ticketing/` (IncidentStatus extiende `InProgress/Resolved/Closed` + `CanTransitionTo`; Incident gana `StartProgress/Resolve/Close/Reopen/Assign/AddComment` + `AssignedTo/AssignedAt`; hija `IncidentComment` con VO `CommentBody`/`IncidentCommentId`; eventos `IncidentStateChanged/Assigned/Commented`) + tests.
  - Resultado: matriz D5 con `Closed` terminal; matriz de roles D2 como parámetro (Domain no conoce roles); hijas solo vía raíz; D7/D8/D9 aplicados; eventos con From/To.
  - Aceptación: unit ≥80% del código nuevo; build/format limpios; sin regresión de 005/006.
- [x] **T2 — Application: comandos transition/assign/comments + proyección de timeline** — Owner: `backend-implementer` — Depends: T1
  - ✅ **Evidencia** (commit `d7ed65b`): 24 ficheros solo en Application.Ticketing y tests; `dotnet build` solución 0 warnings; `dotnet test` **221/221 verde** (26 nuevos + regresión 006); format limpio; cobertura código nuevo **95,15% líneas / 93,75% ramas** (huecos restantes clasificados: ramas defensivas con fakes y getters generados). Puertos nuevos: `ITenantRoleReader/ITenantPermissionReader` (matriz D2 con 403 fail-closed), `IAgentPoolResolver` (Agents round-robin + pool extendido assignable), `IIncidentTimelineReader` (proyección AuditLog), `IAssignmentCounter` (índice 0-based por `(org, categoryId)`), `IIncidentStatusGuard` (guard `WHERE status=@from` → conflicto paralelo 409). Auditoría extendida sin body de comentarios. Ratificado: gate `transition` en T4 = member autenticado (matriz D2 en Application es la autorización real — catálogo 003 no da `Incident:Transition` a Reporter); Api.Tests rojos por DI hasta T3 (6 puertos sin registrar — patrón 006), 11 fails de Infrastructure pre-T3 (`ActorId` sin config EF).
  - Paths: `backend/src/Fixedfy.Application.Ticketing/` (puertos `IAgentPoolResolver` (Agents activos del tenant por antigüedad) + `IIncidentTimelineReader` (proyección AuditLog por incidente, internos filtrados por permiso); comandos `TransitionIncident` (matriz de roles + update condicional `WHERE status=@from` → conflicto paralelo → `409`), `AssignIncident` (manual/auto con contador; `AlreadyAssigned`/`InvalidAssignee`/`EmptyAgentPool`), `AddIncidentComment` (D8/D9); `GetIncidentQuery` extendido con `timeline`; `ListIncidentsQuery` con `assigned-to`; validadores) + tests.
  - Aceptación: unit de handlers (éxito/errores US-1…US-4, rotación del pool, conflicto paralelo); sin DbContext; sin tipos de Identity; cobertura ≥80% nueva.
- [x] **T3 — Persistence: asignación, comentarios, contador de round-robin y migración** — Owner: `database-implementer` — Depends: T2
  - ✅ **Evidencia** (commit `1074280`, 6 sesiones): migración `AddIncidentLifecycle` aditiva sin FK/deriva (Designer/Neutro corregido — bug real: types Npgsql envenenados rompían `MigrateAsync` en SQL Server); 6 puertos EF registrados en DI; guard ExecuteUpdate condicional con staging `AutoDetectChangesEnabled=false` (verificado); contador atómico con read-your-own-writes validado dual; timeline con summary estructurado (filtro SQL traducible + orden en memoria, precedente 004 H16); comentarios vía raíz con hidratación por campo acotada. **Tests**: Infra **379/379** (339 offline SQLite + 40 dual Postgres/SQL Server — concurrencia guard y contador incl.) · Api.Tests **415/415 con docker** (0 fails; +1 vs baseline por DI) · build/format 0 warnings. Sin PENDING_DYNAMIC_TEST. Limitaciones documentadas: snapshot Npgsql-flavored (solo tooling, no runtime); 4 ficheros con format whitespace (diff vacío con `--ignore-all-space`).
  - Paths: `backend/src/Fixedfy.Infrastructure/Persistence/` (Configurations Incident extiende, `IncidentCommentConfiguration`, `AssignmentCounterConfiguration`, repos/puertos T2 incl. `EfAgentPoolResolver` (Memberships del tenant × Users), `EfIncidentTimelineReader` (AuditLog por entityId con actor-email tenant-scoped), `EfAssignmentCounter` (patrón 006)) + Migración `AddIncidentLifecycle` + tests dual-BD (incl. concurrencia de transición paralela y del contador).
  - Aceptación: migración aditiva sin deriva; sin SQL de motor; suites en verde (incl. Api.Tests offline completa).
- [ ] **T4 — Api: endpoints transition/assign/comments, detalle extendido, guardián swagger** — Owner: `backend-implementer` — Depends: T3
  - Paths: `backend/src/Fixedfy.Api/` (Contracts, `IncidentEndpoints` extiende, `IncidentTexts` +4 claves, TenancyProblemWriter 409/422, OpenApi examples + guardián) + tests Api.Tests (integración dual-BD US-1…US-4, matriz de permisos por rol, internos invisibles a Reporter, timeline, aislamiento, gates).
  - Aceptación: dual-BD real por motor; regresión completa offline; format limpio.

## Web y móvil

- [ ] **T5 — Web: acciones, comentarios, asignación y timeline** — Owner: `web-implementer` — Depends: T4
  - Paths: `frontend-web/src/features/incidents/` (detalle extendido con acciones por estado/rol, panel de asignación, comentarios público/interno, timeline; lista con chip extendido y `assigned-to`), api-client regenerado vía fixture, i18n, tests.
  - Aceptación: Vitest+RTL ≥70% del nuevo código; paridad i18n; lint/build/typecheck limpios.
- [ ] **T6 — Mobile: transiciones, comentarios y timeline** — Owner: `mobile-implementer` — Depends: T4
  - Paths: `mobile/src/features/ticketing/` + pantallas (acciones por rol, comentarios con marca interna, timeline read-only; lista con chip y asignado), i18n, tests Jest (anti-XSS incluido).
  - Aceptación: Jest en verde; typecheck/lint/i18n-check limpios.
- [ ] **T7 — Verificación spec↔código** — Owner: orquestador (`openspec-verify-change`) — Depends: T6
  - Aceptación: requisitos/escenarios del delta satisfechos o con triage; evidencia en tasks.
- [ ] **T8 — Cierre (sync + archivo + PR)** — Owner: orquestador — Depends: T7
  - Aceptación: triage; sync `openspec/specs/ticketing-lifecycle/`; archivo; PR apilada base `main`; auditoría OWASP de puerta de fase (Fase 2: 005–008) tras fusionar 008.
