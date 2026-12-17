# Informe de verificación: ticketing-create-incident (spec 006)

> T7 · Orquestador · 2026-12-17 · Verificación spec↔código según skill `openspec-verify-change` (schema `spec-driven`).

## Summary

| Dimensión | Estado |
|---|---|
| Completeness | **8/10 tareas** de implementación completas (T7/T9 son el propio cierre); **5/5 requisitos** con implementación localizada |
| Correctness | **5/5 requisitos ADDED cubiertos · 14/14 escenarios** con implementación y test (o pendiente externo registrado) |
| Coherence | D1–D8, D-T5 (web/móvil) y las decisiones de implementación seguidas; desviaciones con triage registrado |

## Evidencia por requisito (delta `specs/ticketing-create-incident/spec.md`)

### R1 — Creación de incidencia con referencia única por tenant ✅
- `backend/src/Fixedfy.Domain.Ticketing/Incident.cs` (fábrica con estado `Open`, evento exacto) · `Reference.Next/ Create` (`INC-NNNNNN`, ≥6 dígitos).
- Guardas en orden: `Commands/CreateIncidentCommand.cs` (forma → taxonomía → **`IQuotaGuard.AllowCreateTicket` línea 146** → **`TryIncrementAsync` + insert con `MaxReferenceAttempts=3` líneas 96/152-154** → `Incident.ReferenceConflict`).
- Persistencia: `EfReferenceCounter` (contador atómico con `ExecuteUpdate` + upsert, concurrency token `Version`), índice único real dual-BD, `ReferenceConflictException` con rollback.
- Escenarios: 201+Location+`IncidentCreated` auditado sin PII (Api.Tests 31 casos + dual-BD) · `QuotaExceeded` **con el guard REAL** (`Billing:Enabled=true`, Mock, `MaxTicketsPerMonth=0` → 403 sin efectos laterales) · **concurrencia 8 paralelas → INC-000001..8 sin pérdidas, probada en Postgres y SQL Server** · 400 de forma.

### R2 — Categoría y prioridad activas del tenant ✅
- `CreateIncidentCommand` valida contra repos de 005: null **o `IsActive=false`** → `Incident.InvalidCategory`/`InvalidPriority` (códigos en `IncidentErrors.cs`).
- Mapeo 422 uniforme en `TenancyProblemWriter` (inexistente ≡ cross-tenant ≡ inactiva, misma respuesta).
- Escenarios: taxonomía inválida ×3 casos (tests Api: Unknown/CrossTenant/Inactive) · prioridad análoga. Web/móvil: selectores **solo `is-active`** reutilizando las keys de 005 sin fetch duplicado (probado en ambos).

### R3 — Lista paginada compartida del tenant ✅
- `Queries/ListIncidentsQuery.cs` (defaults 1/20, page ≥1, pageSize 1..100) + `IncidentPage.Total` → cabecera `X-Total-Count` en `IncidentEndpoints.cs:115` (convención roadmap §4).
- Orden: **F-01 corregido en T3b** — `EfIncidentRepository.ListPagedAsync` ordena `Reference DESC` **antes de Skip/Take** (desviación ratificada: SQLite/EF no traduce `ORDER BY` sobre `DateTimeOffset` — preexistente; `Reference DESC ≡ CreatedAt DESC` con reloj coherente, orden total por índice único). Test multi-página reactivado en verde (`page=1` → `[INC-000003, INC-000002]`, `page=2` → `[INC-000001]`).
- Escenarios: lista con total + items sin `description` · paginación 400 · **aislamiento A-no-ve-B** (filtro global + repos, tests Api e Infrastructure).

### R4 — Detalle uniforme sin oráculo ✅
- `Queries/GetIncidentQuery.cs` (`Incident.NotFound` uniforme) → 404 `IncidentNotFound` idéntico cross-tenant ≡ inexistente (Api.Tests + dual-BD: `ListAndDetail_…UniformCrossTenant404` en ambos motores).

### R5 — Web y móvil para crear, listar y ver ✅
- **Web** (`frontend-web/src/features/incidents/`): lista paginada, crear (RHF+zod, selectores activos), detalle read-only; **anti-XSS probado** (`<script>`/`<img onerror>`/`javascript:` literales, `querySelector('script')` null, spy de `alert` 0 llamadas — `dangerouslySetInnerHTML` solo aparece en comentarios que lo prohíben); 497/497 tests, cobertura feature ≥70% (api/components/hooks 100%).
- **Móvil** (`mobile/src/features/ticketing/` + pantallas + rutas Expo Router tipadas): crear/lista/detalle online (D4), cache propia observable (desviación ratificada: plan §6 sin dependencias nuevas; 013 sustituye por TanStack persist); **367/367 tests**, guard estático de 10 tests (sin WebView/`dangerouslySetInnerHTML`/fetch suelto/secretos — la única mención de WebView es un comentario que lo prohíbe); i18n ES/EN parada bidireccional.
- Escenarios: web crea y ve (navegación al detalle + aviso) · móvil crea y ve (`replace` al detalle con `created:'1'`) · **contrato sincronizado**: T8 — operationIds camel en todo el doc vivo con barrera anti-Pascal, fixtures web/móvil **byte-idénticos** (`9A59E6E7…`), `check:api-client` ambos en verde, tipos sin `any`.

## Triage de hallazgos

| ID | Hallazgo | Confianza | Triage | Justificación |
|---|---|---|---|---|
| F-01 | `ListPagedAsync` paginaba sin `OrderBy` → US-2 violado en multi-página | Confirmado (evidencia de dump de BD) | **FIXED (T3b, `b815da9`)** | Orden `Reference DESC` pre-paginación; test omitido reactivado y en verde; 2 tests de regresión offline nuevos; dual-BD 10/10. Desviación de clave de orden (`Reference` en vez de `CreatedAt`) RATIFICADA y documentada en doc-comment. |
| F-02 | Flake `JwtSigningKeyStartupTests.Host_Production…` (2/3 corridas completas, verde aislado) — preexistente de 004, carrera del test host | Confirmado | **DEFERRED → 015** (estabilidad CI) | Fuera del alcance de T4; assert NO debilitado; requiere investigación del ciclo de vida de `WebApplicationFactory` en Production. Responsable: backend-implementer (015). |
| D-01 | `status: "Open"` (VO) vs `"open"` ilustrativo de la spec | Confirmado | **ACCEPTED** | La spec declara `"open"` como ilustrativo; el VO es la fuente de verdad; replicado coherentemente en web y móvil con fallback `unknown` por `t()`. |
| D-02 | Cache propia del feature móvil en vez de TanStack Query | Confirmado | **ACCEPTED** | Plan §6 prohíbe dependencias nuevas; semántica React Query replicada con keys canónicas y TTL 15 s; **013 la sustituirá** por persist+SQLite+outbox (registrado). |
| R-01 | `X-Total-Count` no declarado en el doc vivo de `listIncidents` (patrón igual que `listUsers` desde 003) | Confirmado (residual T8) | **DEFERRED → 015** | Es declarativo en el doc; fixture sí lo declara; móvil degrada correctamente. Reviso con el resto de gaps del doc en 015. |
| R-02 | Gestos reales (pull-to-refresh) y render del tab/modal en expo-router sin dispositivo | No verificable en sesión | **PENDING_DYNAMIC_TEST** | Rutas cubiertas con router mockeado; verificación humana en demo (igual que H-04 de 005). |
| R-03 | `eslint-config-expo` 58 activa `react-hooks/refs` y `set-state-in-effect` | Confirmado | **SUGGESTION → 013** | La capa de datos móvil ya adoptó el patrón external-store compatible; registrar al migrar a TanStack. |

## Issues

- **CRITICAL**: ninguno.
- **WARNING**: ninguno (F-01 ya FIXED; F-02 y R-01 DEFERRED justificados; R-02 pendiente externo registrado).
- **SUGGESTION**: R-03 (+ nota de claves `incident.status.*` futuras de 007 con fallback ya a prueba).

## Final assessment

**No critical issues. 0 warnings en abierto (1 FIXED, 3 DEFERRED/ACCEPTED justificados) y 1 sugerencia. All checks passed. Ready for archive** — condicionado en T9 al rebase de la rama sobre `main` y a la CI de la PR (patrón probado en 005).

## Cobertura de pruebas agregada (006)

Backend offline **1.320/1.320** (Domain 22 · Domain.Ticketing 122 · Application 7 · Application.Ticketing 154 · Application.Identity 205 · Domain.Identity 165 · Infrastructure 297 · Api 348) · **dual-BD real 10/10** (Infrastructure 6/6 + Api 4/4, por motor) · **web 497/497** (cobertura 93,13%) · **móvil 367/367** (21 suites) · gates: format/typecheck/lint/i18n-check/check-api-client/check-session-gate limpios.
