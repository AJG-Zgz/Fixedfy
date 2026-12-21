# Tareas: ticketing-lifecycle (spec 007)

> Espejo ejecutable de `specs/007-ticketing-lifecycle/tasks.md` (T1–T8). Un único Owner por tarea; sin solapamiento de ficheros entre tareas paralelas.
> Marca `[x]` solo con test en verde (incluida dual-BD y aislamiento de tenant donde toca).

## Backend

- [x] T1 Domain: `IncidentStatus` extiende estados + `CanTransitionTo`; `Incident` transiciones/asignación; hija `IncidentComment`; eventos con From/To
  - Owner: backend-implementer
  - Depends on: none
  - Scope: `backend/src/Fixedfy.Domain.Ticketing/**` + tests
  - Acceptance: matriz D5 con `Closed` terminal; matriz de roles como parámetro; hijas solo vía raíz; unit ≥80%; build/format limpios.
  - ✅ **Evidencia** (commit `ea07945`): 195/195 tests verde; cobertura código nuevo 98–100%; build/format limpios; máquina D5 (4 aristas, `Closed` terminal), matriz D2 por flags fail-closed sin oráculo, hija vía raíz (ctor internal), eventos con From/To sin PII.

- [x] T2 Application: comandos transition (update condicional)/assign (manual+round-robin)/comments; puertos `IAgentPoolResolver`/`IIncidentTimelineReader`; queries extendidas; validadores
  - Owner: backend-implementer
  - Depends on: T1
  - Scope: `backend/src/Fixedfy.Application.Ticketing/**` + tests
  - Acceptance: matriz de roles por handler; errores sin oráculo; sin DbContext/Identity; cobertura ≥80% nueva.
  - ✅ **Evidencia** (commit `d7ed65b`): 221/221 tests verde; cobertura nuevo 95,15%/93,75%; 6 puertos definidos; matriz D2 con 403; guard de estado vía `IIncidentStatusGuard`; auditoría sin PII. Api.Tests rojos por DI → T3 registra los 6 puertos.

- [x] T3 Persistence: configuraciones, repos, contador de round-robin, proyección timeline, migración `AddIncidentLifecycle`
  - Owner: database-implementer
  - Depends on: T2
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` + Migrations + tests dual-BD
  - Acceptance: migración aditiva sin deriva; concurrencia de transición y contador dual-BD; sin SQL de motor.
  - ✅ **Evidencia** (commit `1074280`): Infra 379/379 (dual Postgres+SQL Server incl.), Api.Tests 415/415 con docker; migración aditiva sin deriva; guard/contador bajo concurrencia real dual; sin SQL de motor; bug del Designer (types Npgsql) corregido.

- [x] T4 Api: endpoints transition/assign/comments, detalle extendido, guardián swagger, integración
  - Owner: backend-implementer
  - Depends on: T3
  - Scope: `backend/src/Fixedfy.Api/**` + `backend/tests/FixedfyApi.Tests/**`
  - Acceptance: US-1…US-4 dual-BD; matriz de permisos probada; fuga de internos probada; regresión completa; format limpio.
  - ✅ **Evidencia** (commits `ab2cd08` + `22402bf`): Api.Tests **490/490 dual** con matriz de roles, carrera paralela, fugas de internos y auditoría sin body; guardián swagger + fixture canónico byte-idéntico; format solución limpio; bug real del guard corregido.

## Web y móvil

- [x] T5 Web: acciones por estado/rol, asignación, comentarios, timeline, chip extendido
  - Owner: web-implementer
  - Depends on: T4
  - Scope: `frontend-web/src/features/incidents/**`, api-client regenerado vía fixture, i18n, tests
  - Acceptance: Vitest+RTL ≥70% nuevo; paridad i18n; lint/build/typecheck limpios.
  - ✅ **Evidencia** (commit `b2d1086`): 558/558 tests, cobertura feature ≥70%, lint/typecheck/build limpios, i18n paridad, anti-XSS; capacidades por sondeo + downgrade 403 (sin `can()` en 003 — a ratificar en T7).

- [x] T6 Mobile: transiciones, comentarios, timeline read-only
  - Owner: mobile-implementer
  - Depends on: T4
  - Scope: `mobile/src/features/ticketing/**`, `mobile/app/**`, `mobile/src/i18n/**`, tests Jest
  - Acceptance: Jest en verde con anti-XSS; typecheck/lint/i18n-check limpios.
  - ✅ **Evidencia** (commit `d188f69`): Jest 475/475 con anti-XSS; typecheck/lint/i18n-check verdes; cache invalidada con reconciliación 409; solo auto-assign (limitación documentada); `PENDING_DYNAMIC_TEST` en dispositivo → T7.

## Verificación y cierre

- [x] T7 Verificación spec↔código (`openspec-verify-change`)
  - Owner: orquestador
  - Depends on: T6
  - Acceptance: requirements/escenarios del delta satisfechos o con triage.
  - ✅ **Evidencia**: No critical; 2 warnings triageados (W1 capacidades convergentes ACCEPTED/mejora `/me` v1.1; W2 asignación manual UI limitada ACCEPTED/endpoint pool v1.1); PENDING_DYNAMIC_TEST en dispositivo móvil registrado para revisión.

- [x] T8 Cierre: triage, sync de specs, archivo y PR
  - Owner: orquestador
  - Depends on: T7
  - Acceptance: triage; sync `openspec/specs/ticketing-lifecycle/`; archivo; PR base `main`; auditoría OWASP de puerta de fase (Fase 2: 005–008) tras fusionar 008.
  - ✅ **Evidencia** (commits `3be3696` + `861b935`): triage W1/W2 ACCEPTED (mejoras v1.1); sync + archivo `2026-12-21-ticketing-lifecycle` (validate passed); PR a `main`.
