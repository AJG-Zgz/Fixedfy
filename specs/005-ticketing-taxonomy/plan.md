# Plan 005: Ticketing — Taxonomía configurable

> Spec: `specs/005-ticketing-taxonomy/spec.md` · Tareas: `specs/005-ticketing-taxonomy/tasks.md`
> Decisiones D1–D4 aprobadas por el usuario (2026-12-16); D5 (idioma de defaults) ratificada con la aprobación de la spec.

## 1. Bounded contexts tocados

| Contexto | Impacto |
|---|---|
| **Ticketing** | **Nace** con esta spec: proyectos `Fixedfy.Domain.Ticketing` y `Fixedfy.Application.Ticketing` (D1). |
| Identity & Tenancy | **Sin cambios de código**: se consumen los contratos existentes (fallback policy, políticas de permiso, gates, `AuditLog`, `ITenantContext`). El catálogo de permisos de 003 ya contiene `Tenant:Configure`; no se añaden permisos. |
| Billing | Sin tocar (`IQuotaGuard` no interviene: nada de esta spec es facturable). |

## 2. Agregados y reglas (resumen)

- Raíces: **`Category`** y **`Priority`** (una transacción = un agregado). Entidades sin hijas.
- VOs: `CategoryId`, `PriorityId`, `TaxonomyName` (+ `NameKey` normalizado derivado), `TaxonomyDescription?`, `SortOrder` (1..100).
- Reglas: sin borrado físico (solo desactivar); unicidad de `NameKey` por tenant y tipo (índice único BD); límite ≤200 entradas por tipo y tenant (`TaxonomyLimitExceeded`); defaults de D5 como `TaxonomyDefaults` (Domain).
- Eventos: `CategoryCreated/Updated`, `PriorityCreated/Updated` (emisión solo; consumidores en 009).

## 3. Contrato API (nuevo, no breaking)

`GET|POST /api/v1/categories`, `PATCH /api/v1/categories/{id}`, `GET|POST /api/v1/priorities`, `PATCH /api/v1/priorities/{id}` — detalle de cuerpos, códigos y errores en spec §5. Auth: lectura con membership activa; mutaciones con `Tenant:Configure`. Swagger con ejemplos; regeneración de `frontend-web/src/api-client` tras el cambio de contrato.

## 4. Migración EF (agnóstica)

- **`AddTicketingTaxonomy`** (aditiva): tablas `Ticketing.Categories` / `Ticketing.Priorities` (o `Categories`/`Priorities` en el esquema único actual — decidirá el implementador siguiendo la convención de 003 con `TenancySchema`; el nombre físico no es parte del contrato) con:
  - `Id` (PK), `OrganizationId` (NOT NULL, **dispara la convención de tenant** `TenantModelConvention`: filtro global + índice de apoyo), `Name` (≤100), `NameKey` (≤100, índice único `(OrganizationId, NameKey)` por tabla), `Description` (≤500, nullable, solo categorías), `SortOrder` (int, solo prioridades), `IsActive` (bool), `CreatedAt`, `UpdatedAt?` (DateTimeOffset).
  - Sin FK a Organizations necesario para el filtro (misma política de 003 para Membership; el índice de tenant sí); sin SQL específico de motor; backfill innecesario (tablas nuevas vacías).
- Tests dual-BD de migración/constraints/índice único en Postgres + SQL Server.
- Seed dev: **sin cambios** (D3: la semilla perezosa cubre el tenant de dev al primer GET).

## 5. i18n

- Backend: `TicketingTexts.resx` ES/EN (§7 de la spec) — CI falla si falta paridad.
- Web: `taxonomy.*` en `es.json`/`en.json` — paridad verificada en test.

## 6. Dependencias nuevas

**Ninguna** (§9 OSS: nada que declarar; MediatR/FluentValidation ya presentes y licenciados en el plan de 002/003).

## 7. Tests (resumen)

Unit Domain ≥80% · unit Application (handlers + validadores) · integración Api dual-BD (Postgres + SQL Server) con semilla idempotente, aislamiento A-no-ve-B y 404 sin oráculo cross-tenant · web Vitest+RTL ≥70% · seguridad negativa (403/404/401, diffs de auditoría limpios).

## 8. Riesgos y decisiones abiertas

- Ninguna bloqueante. Único punto fino: carrera de la semilla perezosa → resuelta por índice único + relectura (spec US-1); el implementador de T3/T4 debe demostrarlo con test dual-BD de concurrencia o, como mínimo, con test secuencial de doble GET + índice (CI dual-BD valida el constraint real).
- El nombre físico de tablas sigue la convención vigente de 003 (no es contrato).

## 9. Cobertura de verificación

Criterios de `AGENTS.md` §11: spec/plan/tasks enlazados · reglas en Domain, casos de uso en Application, repos en Infrastructure tras puertos, controllers finos · tests verde + aislamiento tenant + dual-BD · OpenAPI + i18n ES/EN + auditoría + ProblemDetails · sin dependencias nuevas (license-check intacto) · README no cambia arquitectura global (solo se añaden proyectos del contexto — anotar en PR) · escenarios del delta OpenSpec satisfechos.
