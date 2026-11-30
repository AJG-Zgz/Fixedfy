# Tasks — Spec {NNN}: {título}

> Lista TDD numerada T1..Tn. Reglas: **test fallando antes que código**; `[x]` solo con el test en verde; una tarea → PR pequeño (≤400 líneas) con `Closes specs/{NNN}`.

**Convenciones**: rama `feat/specs-{NNN}-{kebab}` · Conventional Commits (`feat(ticketing): ...`) · tests `Method_Scenario_Expected` · orden Domain → Application → Infrastructure → Api → Frontend/Mobile → i18n → cierre.

## Backend

- [ ] **T1** — Test unitario de la regla de dominio {regla} (rojo)
- [ ] **T2** — Domain: implementar {regla} en la raíz {Agregado} hasta verdear T1
- [ ] **T3** — Tests de integración del caso de uso {Handler} con Testcontainers dual-BD (rojo)
- [ ] **T4** — Application: handler MediatR + puerto `I{Recurso}Repository` hasta verdear T3
- [ ] **T5** — Infrastructure: `IEntityTypeConfiguration` + migración EF genérica + global query filter por `OrganizationId` + test de aislamiento tenant
- [ ] **T6** — Api: controller fino + FluentValidation + `[Authorize(Policy="...")]` + Swagger/OpenAPI con ejemplo
- [ ] **T7** — Auditoría `AuditLog` de las mutaciones + keys `.resx` ES/EN

## Frontend web

- [ ] **T8** — Regenerar api-client desde `/swagger/v1/swagger.json`
- [ ] **T9** — Test Vitest+RTL de {componente/hook} (rojo)
- [ ] **T10** — `features/<context>/`: componente + React Query + zod + `t()` ES/EN hasta verdear T9

## Móvil

- [ ] **T11** — Test Jest de {lógica/hook/outbox} (rojo)
- [ ] **T12** — Ruta Expo Router + cache SQLite/offline + i18n ES/EN hasta verdear T11

## Cierre

- [ ] **T13** — `dotnet format` + ESLint en verde · `license-check` · README/docs si cambió la arquitectura
- [ ] **T14** — Verificación con `openspec-verify-change` (spec {NNN}) y auditoría `owasp-security-coordinator` sin hallazgos bloqueantes; corregir los que haya con el agente de área

> Ajusta el esqueleto a la spec real: elimina áreas que no apliquen, añade una tarea T por cada criterio GWT adicional y mantén la numeración correlativa.
