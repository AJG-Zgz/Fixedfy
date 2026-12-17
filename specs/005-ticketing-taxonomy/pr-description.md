## Spec 005 — Ticketing: taxonomía configurable (categorías y prioridades)

Closes specs/005-ticketing-taxonomy · Cambio OpenSpec archivado: `openspec/changes/archive/2026-12-16-ticketing-taxonomy/` (proposal, delta, design, tasks, verification-report con triage).

> **PR apilada**: base = `feat/specs-004-identity-2fa-rgpd` (PR #9). Muestra solo los commits de 005; al fusionarse #9, GitHub retarget la base a `main` automáticamente.

### Resumen
- **Taxonomía por tenant** (primera spec del contexto Ticketing): agregados `Category` y `Priority` en proyectos por contexto (`Fixedfy.Domain.Ticketing` / `Fixedfy.Application.Ticketing`), unicidad de nombre por tenant vía `NameKey` normalizado + índice único `(OrganizationId, NameKey)` (portable dual-BD), **sin borrado físico** (solo `is-active`), límite de 200 entradas por tipo (`422 TaxonomyLimitExceeded`).
- **Semilla perezosa de defaults** al primer `GET` de un tenant vacío (5 categorías + 4 prioridades, D5), idempotente ante carrera por índice único; auditoría `TaxonomySeeded`.
- **API**: `GET|POST /api/v1/categories`, `PATCH /api/v1/categories/{id}`, `GET|POST|PATCH /api/v1/priorities[/id]` — lectura para cualquier member activa, mutaciones con `Tenant:Configure` (catálogo de 003 sin cambios); ProblemDetails ES/EN; 404 uniforme sin oráculo cross-tenant.
- **Web**: `/settings/taxonomy` (gate de UI por sondeo `GET /users`), CRUD accesible AA, i18n ES/EN, api-client regenerado.
- **FIX-01**: documento swagger en kebab-case = runtime (guardián de contrato de 26 casos); `Location`/401 declarados en taxonomía; operationIds camel.

### Checklist (AGENTS §10)
- [x] Tests dual-BD **reales** (Postgres 16 + SQL Server 2022): Infrastructure 16/16 + Api 8/8 por motor
- [x] Swagger actualizado (kebab = runtime; ejemplos; api-client web regenerado desde fixture determinista con `check:api-client` OK)
- [x] i18n ES/EN con paridad (backend `TicketingTexts`, web `taxonomy.*`, test de paridad + `i18n-check.mjs`)
- [x] License-check: **sin dependencias nuevas** (§9 sin cambios)
- [x] Audit log en toda mutación (seed + CRUD) vía `ITaxonomyAuditLogger` sobre la tabla `AuditLogs` existente (diffs sin PII)

### Verificación (openspec-verify-change)
- **4/4 requisitos, 13/13 escenarios**; 0 críticos (`verification-report.md`)
- Pruebas: Domain.Ticketing 67/67 (cobertura 88.9%/91.7%) · Application.Ticketing 88/88 (94.8%/81.5%) · Infrastructure 302/302 (278 offline + 24 dual-BD real) · Api.Tests 309/309 offline + 8/8 dual-BD real · Web 449/449 (feature ≥70%)
- **E2E real**: smoke completo contra Postgres 16 + API (semilla auditada en BD, 201+Location, 409 ES/EN, aislamiento A-no-ve-B, 404 sin oráculo)

### Triage de hallazgos
- H-01 swagger naming ≠ runtime → **FIXED** (FIX-01)
- H-02 handlers sin captura de conflicto (traducción 409 en endpoint) → **ACCEPTED** (comportamiento verificado)
- H-03 fixtures web/móvil divergentes · H-05a operationIds 002–004 Pascal · H-05b Location/401 de 003 → **DEFERRED a 006/015** (T8 de 006 cierra fixtures + operationIds)
- H-04 E2E con stack real → **PASS** (2026-12-16; residuo: click-through de UI como verificación humana de demo)

### Pendiente registrado (nunca como PASS)
- Auditoría OWASP de **puerta de fase** (Fase 2: 005–008) tras fusionar 006–008, según roadmap §2.4.
- Render Markdown rico, Kanban, uso de taxonomía en incidencias → 006/011.
