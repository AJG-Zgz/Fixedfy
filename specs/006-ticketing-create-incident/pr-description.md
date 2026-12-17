## Spec 006 — Ticketing: creación de incidencias (`Incident`)

Closes specs/006-ticketing-create-incident · Cambio OpenSpec archivado: `openspec/changes/archive/2026-12-17-ticketing-create-incident/` (proposal, delta, design, tasks, verification-report con triage). Spec principal sincronizada: `openspec/specs/ticketing-create-incident/spec.md`.

### Resumen
- **Primer valor de negocio del MVP**: agregado `Incident` (título, descripción Markdown, categoría, prioridad, estado `Open`) con **referencia humana por tenant** `INC-NNNNNN` (contador atómico con `ExecuteUpdate` + concurrency token + índice único como defensa final; reintentos máx. 3 ante carrera).
- **Guardas ordenadas**: forma → taxonomía activa del tenant (`422 InvalidCategory/InvalidPriority` sin oráculo) → **cuota `IQuotaGuard.AllowCreateTicket`** (NoOp con billing off; `403 QuotaExceeded`) → contador → insert.
- **API**: `POST /api/v1/incidents` (201+Location), `GET /api/v1/incidents?page&pageSize` (+`X-Total-Count`, board compartido del tenant), `GET /api/v1/incidents/{id}` (404 uniforme sin oráculo). Permisos `Incident:Create`/`Incident:View` del catálogo de 003 (sin cambios). ProblemDetails ES/EN, swagger kebab con guardián extendido (26 casos).
- **Web**: `features/incidents/` — lista paginada, crear (RHF+zod, selectores solo activos), detalle read-only con **descripción como texto plano seguro (anti-XSS probado)**.
- **Móvil**: `features/ticketing/` — crear/lista/detalle online (D4), cache propia observable (desviación ratificada: plan §6 sin dependencias nuevas; 013 la sustituye), rutas Expo Router tipadas, guard estático anti-XSS/secretos.
- **Deuda de 005 cerrada (T8)**: operationIds camel en todo el doc vivo con **barrera anti-Pascal** en el guardián; fixtures web/móvil **byte-idénticos** (`9A59E6E7…`); Location/401 declarativos en 003.

### Checklist (AGENTS §10)
- [x] Tests dual-BD **reales** (Postgres 16 + SQL Server 2022): Infrastructure 6/6 + Api 4/4 por motor — **incluido el test de concurrencia del contador (8 creaciones paralelas → `INC-000001..000008` sin duplicados, en ambos motores)**
- [x] Swagger actualizado (kebab = runtime; ejemplos; `check:api-client` web y móvil en verde desde fixture canónico único)
- [x] i18n ES/EN con paridad (backend `IncidentTexts`, web `incident.*` 60 claves, móvil `incident.*` 60 claves — `i18n-check.mjs` + tests de paridad)
- [x] License-check: **sin dependencias nuevas** (§9 sin cambios)
- [x] Audit log en toda mutación (`IncidentCreated`/`IncidentCreateFailed` vía `IIncidentAuditLogger` sobre `AuditLogs`; diff sin descripción ni emails)

### Verificación (openspec-verify-change, T7)
- **5/5 requisitos, 14/14 escenarios**; 0 críticos, 0 warnings en abierto (`verification-report.md`)
- Pruebas: backend offline **1.320/1.320** · dual-BD real **10/10** · web **497/497** (cobertura 93,13%) · móvil **367/367** (21 suites) · gates format/typecheck/lint/i18n-check/session-gate limpios
- **F-01 FIXED en T3b**: defecto de paginación multi-página detectado y corregido (orden antes de `Skip/Take`), con test reactivado y desviación de clave de orden (`Reference DESC`) ratificada y documentada

### Triage de hallazgos
- F-01 orden multi-página → **FIXED** (T3b)
- F-02 flake `JwtSigningKeyStartupTests` (preexistente 004, carrera de test host) → **DEFERRED a 015** (estabilidad CI)
- D-01 `status: "Open"` vs `"open"` ilustrativo → **ACCEPTED** (VO fuente de verdad, replicado web/móvil)
- D-02 cache móvil propia → **ACCEPTED** (plan §6; 013 la sustituye)
- R-01 `X-Total-Count` no declarado en doc vivo de `listIncidents` → **DEFERRED a 015** (patrón igual que `listUsers`)
- R-02 gestos reales en dispositivo → **PENDING_DYNAMIC_TEST** (demo humana, patrón 005)
- R-03 `eslint-config-expo` 58 hooks rules → **SUGGESTION a 013**

### Pendiente registrado (nunca como PASS)
- **Auditoría OWASP de puerta de fase** (owasp-security-coordinator, ámbito Fase 2: 005–008) tras fusionar 007–008, según roadmap §2.4.
- Render Markdown rico (011), offline móvil/outbox (013), cuotas reales de billing (014).
- Despliegue automatizado (GHCR + environment `production` + migraciones idempotentes + rollback) → **015** (candidata registrada con el usuario).
- Capa agéntica v1.1 → **candidata registrada** en `docs/roadmap-mvp.md` §5.
