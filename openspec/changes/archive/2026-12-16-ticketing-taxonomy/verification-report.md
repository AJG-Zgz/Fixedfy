# Informe de verificación: ticketing-taxonomy (spec 005)

> T6 · Orquestador · 2026-12-16 · Verificación spec↔código según skill `openspec-verify-change` (schema `spec-driven`).

## Summary

| Dimensión | Estado |
|---|---|
| Completeness | **6/8 tareas** (T6/T7 son el propio proceso de cierre); **4/4 requisitos** con implementación localizada |
| Correctness | **4/4 requisitos ADDED cubiertos · 13/13 escenarios** con implementación y test (o registrado como pendiente externo) |
| Coherence | Decisiones D1–D5, D-T5-1, D-T5-2 y FIX-01 seguidas; desviaciones registradas con triage |

## Evidencia por requisito (delta `specs/ticketing-taxonomy/spec.md`)

### R1 — Agregados de taxonomía por tenant con unicidad y desactivación ✅
- `backend/src/Fixedfy.Domain.Ticketing/Category.cs` · `Priority.cs` (Deactivate/Reactivate idempotentes, sin borrado físico; NameKey recalculado) · `TaxonomyRules.cs:19` (`EnsureWithinLimit` → `Taxonomy.LimitExceeded`).
- Unicidad: índice único `(OrganizationId, NameKey)` en `CategoryConfiguration/PriorityConfiguration` + `TaxonomyUniqueViolationTranslator` (dual-BD real 8/8 con violación por motor) + precomprobación en handlers.
- Escenarios: 409 duplicado (Api.Tests Categories/Priorities, Theory mayúsculas/trim) · 422 límite (200 sembradas vía DbContext) · PATCH sin borrado (test is-active + UpdatedAt) · 400 de forma (validators + tests).
- Web: mapeo de códigos `taxonomy-errors.ts` + tests 409/422 traducidos.

### R2 — Lectura y semilla perezosa de defaults ✅
- `Queries/ListCategoriesQuery.cs` · `ListPrioritiesQuery.cs` (semilla todo-o-nada, idempotente ante carrera con relectura; `SeededNames` para audit `TaxonomySeeded`).
- Escenarios: primer GET siembra 5/4 y la respuesta los contiene (tests) · todo-o-nada (tenant con ≥1 no siembra; doble GET paralelo → 1 juego, fake de colisión en Application + índice real dual-BD) · aislamiento de lectura (A-no-ve-B, B no hereda semilla — tests Api).
- Web: listas completas con inactivas señaladas; orden entregado por el backend (sin orden en cliente).

### R3 — Mutaciones exclusivas del Admin ✅
- `Endpoints/CategoryEndpoints.cs:46-66` · `PriorityEndpoints.cs:43-61` (lectura `AuthenticatedPolicy`, mutación `Permissions.TenantConfigure`); catálogo 003 sin cambios.
- Escenarios: 403 Agent/Reporter mutan con lectura 200 (probado en ambos recursos — condición de T2) · 404 uniforme cross-tenant sin oráculo (tests, mismo código/cuerpo) · gates heredados (`PasswordChangeRequired` precede al permiso; `TwoFactorRequired` con `EnforceForTenantAdmin=true` — patrón 004).

### R4 — Auditoría, i18n y contrato observable ✅
- Auditoría: `Behaviors/TaxonomyAuditingBehavior.cs` + `ITaxonomyAuditLogger` → `EfTaxonomyAuditLogger` sobre la MISMA tabla `AuditLogs` (ip/ua NULL); acciones `TaxonomySeeded` (solo si esa petición sembró), `CategoryCreated/Updated`, `PriorityCreated/Updated` (+`Failed` forenses); diffs old→new sin PII (verificado por BD en tests).
- i18n: `TicketingTexts(.resx/.es-ES.resx)` con paridad testeada (backend) + 65 claves `taxonomy.*` ES/EN con test de paridad y `i18n-check.mjs` (CI) en verde.
- Contrato: FIX-01 — swagger vivo en kebab = runtime property a property (theory 22 casos guardián, `TaxonomySwaggerContractTests`); ejemplos aplicados en kebab; `Location`/401 declarados en taxonomía; api-client regenerado desde fixture determinista con `check:api-client` OK.

## Triage de hallazgos

| ID | Hallazgo | Confianza | Triage | Justificación |
|---|---|---|---|---|
| H-01 | Swagger doc camelCase ≠ runtime kebab; camino `FIXEDFY_SWAGGER_URL` producía cliente incompatible; ejemplos no aplicados en kebab | Confirmado (dump del host real) | **FIXED (FIX-01, `8caff92`)** | Corregido y blindado con test guardián (26 casos). |
| H-02 | Handlers Create/Update (T2) no capturan la excepción de conflicto; la traducción a 409 vive en el endpoint (la semilla sí captura en handler) | Confirmado | **ACCEPTED** | Comportamiento correcto observado: doble POST concurrente → 409 (test); la frontera HTTP es el lugar del mapeo; decisión arquitectónica documentada en tasks T4/T2. |
| H-03 | Deriva de fixtures `mobile/fixtures/swagger.sample.json` ≠ web desde 003 (nota "hash idéntico" obsoleta; CI móvil sigue verde) | Confirmado | **DEFERRED → 006** | Reagrupación de fixtures al unificar el contrato de incidencias; sin impacto funcional hoy; responsable: backend-implementer (006). |
| H-04 | Verificación E2E con sesión real contra el stack (era PENDING_DYNAMIC_TEST desde T5) | **EJECUTADA 2026-12-16** (Postgres 16 efímero + API Development; contenedor destruido y entorno limpio) | **PASS (nivel API)** | Smoke completo: health 200 · login admin de seed · `TaxonomySeeded` verificado en AuditLogs por psql (3 entradas) · 201+Location · 409 `CategoryDuplicateName` localizado **ES y EN** · PATCH is-active · orden de prioridades 1..4+7 (tenant B, orden GET→POST) · **aislamiento**: tenant B solo ve sus 5 defaults, PATCH cross-tenant → 404 sin oráculo, `GET /users` sin fuga. Residual declarado: **confirmación de UI con navegador (click-through) queda como verificación humana de la demo** — comandos y pasos en el informe E2E; no bloquea el archivo (el contrato UI está cubierto por tests de contrato Vitest). |
| H-05a | operationIds de 002–004 en doc vivo siguen Pascal vs camel del fixture (regenerar desde el vivo sigue siendo camino no oficial) | Confirmado | **DEFERRED → 006/015** | Renombrar `.WithName` de 002–004 toca route names en producción de contratos ya archivados; el camino oficial es el fixture (D-T5-2). Responsable: backend-implementer (006) o 015 hardening. |
| H-05b | `Location`/401 de endpoints de 003 no declarados en el doc | Confirmado | **DEFERRED** | Uniformar 003 es tarea aparte (fuera del alcance mínimo de FIX-01); el añadido quedó solo en taxonomía. |
| H-06 | Scratches/desvío menor: `TaxonomyExamplesSchemaFilter` del doc vivo vs fixture difieren en `info.description` | Confirmado (menor) | **SUGGESTION** | Reconciliación documental del fixture en 006 junto a H-03. |

## Issues

- **CRITICAL**: ninguno.
- **WARNING**: ninguno (H-04 reclasificado a PASS a nivel API tras la E2E del 2026-12-16; residuo: confirmación de UI con navegador como verificación humana de demo).
- **SUGGESTION**: H-03/H-06 (reconciliación de fixtures, 006) · patrón menor: `AuditLog.Diff` con naming forense interno ≠ kebab del contrato (dato interno, no superficie).

## Final assessment

**No critical issues. 0 warnings (H-04 PASS a nivel API tras E2E real; residuo: click-through de UI como verificación humana de demo) y 2 sugerencias. All checks passed. Ready for archive.** Los DEFERRED (H-02 ACCEPTED, H-03/H-05a/H-05b → 006/015, H-06 SUGGESTION) quedan registrados con responsable y lugar de revisión en el triage.

## Cobertura de pruebas agregada (005)

Domain.Ticketing 67/67 · Application.Ticketing 88/88 (cobertura 94.8%/81.5%) · Infrastructure 278/278 offline + **24/24 dual-BD real** · Api.Tests 309/309 offline + **8/8 dual-BD real** · Web 449/449 (feature ≥70%) · regresión total de la solución offline en verde · `dotnet format` y lint/typecheck/build limpios en todas las áreas.
