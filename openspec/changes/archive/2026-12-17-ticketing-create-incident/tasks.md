# Tareas: ticketing-create-incident (spec 006)

> Espejo ejecutable de `specs/006-ticketing-create-incident/tasks.md` (T1–T9). Un único Owner por tarea; sin solapamiento de ficheros entre tareas paralelas.
> Marca `[x]` solo con test en verde (incluida dual-BD y aislamiento de tenant donde toca).

## Backend

- [x] T1 Domain: agregado `Incident`, VOs, evento `IncidentCreated` y `Reference.Next` *(completado 2026-12-16: 122/122 Ticketing; 1.196 offline en verde; decisiones aceptadas: Create acepta string reference, IncidentEvents.cs separado, CounterOverflow defensivo, Description sin trim; commit `544aff6`)*
  - Owner: backend-implementer
  - Depends on: none
  - Scope: `backend/src/Fixedfy.Domain.Ticketing/**` + `backend/tests/Fixedfy.Domain.Ticketing.Tests/**`
  - Acceptance: `Create` con estado `Open` y evento exacto; sin mutaciones de estado; Domain sin Identity/Billing; unit ≥80%; build/format limpios. ✔

- [x] T2 Application: `CreateIncident` (guardas forma→taxonomía→cuota→contador con reintento), `ListIncidents` (paginación+total), `GetIncident` (404 uniforme), puertos y validadores *(completado 2026-12-16: 154/154; cobertura ≥80%; decisiones aceptadas: TryIncrementAsync devuelve número reservado, IUserDirectory(userId, org) por §15, enriquecimiento por puerto único; rotura esperada de Api.Tests offline (DI) cerrada por T3; commit `171ef12`, rebaseado `ead2a31`)*
  - Owner: backend-implementer
  - Depends on: T1
  - Scope: `backend/src/Fixedfy.Application.Ticketing/**` + tests
  - Acceptance: errores tipados sin oráculo; `TenantId` de `ITenantContext`; sin DbContext/Identity/Billing; unit de handlers y guardas. ✔

- [x] T3 Persistence: configuraciones, repos, contador atómico dual-BD, projection de enriquecimiento, migración `AddIncidents` *(completado 2026-12-16: Infra 296/296 offline (326/326 con dual real); Api.Tests 309/309 offline (372/372 completa); dual-BD REAL 6/6 por motor — concurrencia 8 paralelas → INC-000001..8 sin pérdidas; contador con ExecuteUpdate + version token + upsert; commit `13da33b`)*
  - Owner: database-implementer
  - Depends on: T2
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` + Migrations + `Fixedfy.Infrastructure.Tests`
  - Acceptance: unique `(OrganizationId, Reference)`; convención de tenant; contador con UPDATE condicional + version; **test de concurrencia en Postgres y SQL Server**; sin SQL de motor; deriva "No changes". ✔ (6/6 real)

- [x] T4 Api: endpoints (`POST/GET/GET{id}`), ProblemDetails ES/EN, `X-Total-Count`, cuota (guard REAL en test), swagger kebab + guardián 26 casos, integración *(COMPLETA 2026-12-16: regresión offline 1.015 en verde (Api 344+1 omitido); dual-BD REAL 4/4 = 2 por motor; format limpio; commits `6dce796`+`8cf7795`. Hallazgos escalados: F-01 defecto de orden multi-página en ListPagedAsync (T2/T3) con test pendiente documentado; F-02 flake preexistente de JwtSigningKeyStartupTests)*
  - Owner: backend-implementer
  - Depends on: T3
  - Scope: `backend/src/Fixedfy.Api/**` + `backend/tests/FixedfyApi.Tests/**`
  - Acceptance: US-1…US-3 dual-BD; aislamiento y 403 probados; 422/404/403 según contrato; regresión offline verde; format limpio. ✔ (con F-01 registrado — escenario multi-página de US-2 pendiente de corrección T3b)

## Backend (fix de T4)

- [x] T3b Fix F-01: orden de paginación US-2 *(FIXED 2026-12-16: 1.317/1.317 offline 0 omitidos; dual-BD 6/6 Infra + 4/4 Api por motor; clave SQL `Reference DESC` — desviación ratificada: SQLite/EF no traduce ORDER BY sobre DateTimeOffset, preexistente; commit `b815da9`)*
  - Owner: database-implementer
  - Depends on: T4
  - Acceptance: orden antes de Skip/Take; test multi-página reactivado en verde; regresión completa; format limpio. ✔

## Web y móvil

- [x] T5 Web: features/incidents (formulario, lista paginada, detalle read-only; texto plano seguro), nav, api-client regenerado, i18n *(COMPLETADO 2026-12-17: 497/497 tests (48 nuevos); cobertura 93,13%/83,03% global, feature ≥70% por módulo; lint/typecheck/build/i18n-check limpios; check:api-client OK sin regenerar; ratificaciones: detalle post-creación, chip t(), key con pageSize; commit `869715b`)*
  - Owner: web-implementer
  - Depends on: T4 y T8 (regeneración sobre contrato final)
  - Scope: `frontend-web/src/features/incidents/**`, api-client, i18n, tests
  - Acceptance: Vitest+RTL ≥70%; paridad i18n; sin `fetch`/`any`; lint/build/typecheck limpios. ✔

- [x] T6 Mobile: features/ticketing (crear + lista + detalle online), rutas Expo Router, i18n *(COMPLETADO 2026-12-17: 367/367 tests (247 nuevos, 21 suites); typecheck/lint 0; check:api-client OK; i18n-check + session-gate OK; cache propia en vez de TanStack por plan §6 RATIFICADA (013 sustituye); commits `c3e2dd1`+`5afbee1`; PENDING_DYNAMIC_TEST: gestos/tab real en dispositivo)*
  - Owner: mobile-implementer
  - Depends on: T4 y T8
  - Scope: `mobile/src/features/ticketing/**`, `mobile/app/**`, `mobile/src/i18n/**`, tests Jest
  - Acceptance: Jest del patrón existente en verde; paridad i18n; sin secretos en bundle; navegación tipada. ✔

## Deuda de 005

- [x] T8 Reconciliación de fixtures web/móvil + operationIds camel de 002–004 en el doc vivo (H-03/H-05a/b) *(COMPLETADO 2026-12-16: 1.320/1.320 offline; web 449/449; móvil 120/120; fixtures byte-idénticos SHA256 `9A59E6E7…`; barrera anti-Pascal en guardián; deuda 005 CERRADA; residuales SUGGESTION registrados; commit `9509b61`)*
  - Owner: backend-implementer
  - Depends on: T4 (antes de la regeneración de clientes de T5/T6)
  - Scope: `backend/src/Fixedfy.Api/**` (solo `.WithName` y respuestas declarativas) + `frontend-web/fixtures/swagger.sample.json` + `mobile/fixtures/swagger.sample.json` + guardián ampliado
  - Acceptance: operationIds camel en todo el doc vivo; fixtures idénticos; `check:api-client` web y móvil en verde; suites backend en verde. ✔

## Verificación y cierre

- [x] T7 Verificación spec↔código (`openspec-verify-change`) *(COMPLETADO 2026-12-17: 5/5 requisitos, 14/14 escenarios; 0 críticos; F-01 FIXED, F-02/R-01 DEFERRED→015, R-02 PENDING_DYNAMIC_TEST; informe en `verification-report.md`; Ready for archive)*
  - Owner: orquestador
  - Depends on: T6
  - Acceptance: requirements/escenarios del delta satisfechos o con triage. ✔

- [x] T9 Cierre: triage, auditoría OWASP de puerta de fase (tras fusionar 007–008), sync de specs y archivo *(COMPLETADO 2026-12-17: sync `openspec/specs/ticketing-create-incident/` 11/11; archivo `2026-12-17-ticketing-create-incident`; auditoría de fase registrada como pendiente tras 007–008)*
  - Owner: orquestador
  - Depends on: T7
  - Acceptance: hallazgos con triage; specs sincronizadas; archivo con criterios verdes; auditoría de fase registrada cuando corresponda según roadmap §2.4. ✔
