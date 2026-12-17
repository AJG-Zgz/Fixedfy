# Plan 006: Ticketing — Creación de incidencias

> Spec: `specs/006-ticketing-create-incident/spec.md` · Tareas: `specs/006-ticketing-create-incident/tasks.md`
> Decisiones D1–D4 aprobadas por el usuario (2026-12-16); D5–D8 ratificadas con la aprobación de la spec.

## 1. Bounded contexts tocados

| Contexto | Impacto |
|---|---|
| **Ticketing** | Agregado `Incident` + `ReferenceCounter` + eventos `IncidentCreated`; casos de uso Create/List/Get; migración EF. |
| Identity & Tenancy | Sin cambios de código: permisos `Incident:Create`/`Incident:View` ya existen en el catálogo de 003; `created-by-email` resuelto por join con `Users` (lectura del DbContext, sin tipos de Identity en Ticketing — projection en Infrastructure). |
| Billing | Sin cambios de código: se consume `IQuotaGuard.AllowCreateTicket` (puerto de Application, NoOp ya registrado). |

## 2. Agregados y reglas (resumen)

- Raíces: **`Incident`** (creación inmutable en 006, estado único `Open`) y **`ReferenceCounter`** (por tenant, `LastNumber`; incremento atómico en Infrastructure con `UPDATE` + lectura; defensa final: índice único `(OrganizationId, Reference)`).
- VOs: `IncidentId`, `Reference` (`INC-NNNNNN`), `IncidentTitle` (1..150), `IncidentDescription` (Markdown, 1..10.000), `IncidentStatus` (`Open`, extensible en 007), `ActorId` (Guid opaco — Domain no referencia Identity).
- Validaciones de referencia cruzada (categoría/prioridad activas del tenant) en Application contra los repos de 005 → `422 InvalidCategory/InvalidPriority` sin oráculo.
- Orden de guardas en el caso de uso: forma → taxonomía → **cuota** (`IQuotaGuard.AllowCreateTicket`) → contador atómico → insert (reintento máx. 3 si el índice único detecta carrera).
- Evento: `IncidentCreated` (payload ids + título + taxonomía + actor; consumidores en 009).

## 3. Contrato API (nuevo, no breaking)

`POST /api/v1/incidents` (`Incident:Create`), `GET /api/v1/incidents?page&pageSize` con `X-Total-Count` (`Incident:View`), `GET /api/v1/incidents/{id}` (`Incident:View`). Enriquecimiento `category-name`/`priority-name`/`created-by-email` por join en Infrastructure (projection de lectura). Detalle de cuerpos y errores en spec §5. Swagger kebab + operationIds camel; regeneración de api-client web y móvil.

## 4. Migración EF (agnóstica)

- **`AddIncidents`** (aditiva): tabla `Incidents` (Id PK, OrganizationId NOT NULL → convención de tenant, Reference nvarchar ≤16, Title ≤150, DescriptionMarkdown nvarchar(max)/text ≤10.000 validado por VO, CategoryId/PriorityId Guid NOT NULL, Status nvarchar ≤20, CreatedBy Guid, CreatedAt/UpdatedAt DateTimeOffset) + índice único `(OrganizationId, Reference)` + índices de consulta `(OrganizationId, CreatedAt DESC)` y apoyo de la convención; tabla `ReferenceCounters` (OrganizationId PK, LastNumber int, Version/row para atomicidad dual-BD — patrón `RefreshToken.Version` de 003).
- Sin FK a taxonomía (integridad lógica por validación de Application; evita borrados en cascada — la taxonomía nunca se borra físicamente, D2 de 005).
- Sin FK a Organizations/Users (patrón de 003: índice de tenant + validación en Application).
- Tests dual-BD: migración, índice único, contador atómico bajo concurrencia (Postgres + SQL Server).

## 5. i18n

- Backend: `IncidentTexts` ES/EN (`InvalidCategory`, `InvalidPriority`, `IncidentNotFound`) — paridad en CI.
- Web/móvil: `incident.*` ES/EN — paridad en test y `i18n-check.mjs`.

## 6. Dependencias nuevas

**Ninguna** (§9 OSS: sin cambios; markdown se muestra como texto plano en 006, D2).

## 7. Tests (resumen)

Unit Domain ≥80% · unit Application (handlers, guardas, reintentos, validadores) · integración Api dual-BD (US-1…US-3, contador bajo concurrencia, `X-Total-Count`, cuota con provider denegante, aislamiento, 403) · web Vitest+RTL ≥70% · móvil Jest · seguridad negativa (401/403/404, 422 sin oráculo, anti-XSS estático por texto plano).

## 8. Riesgos y decisiones abiertas

- Contador atómico: la pieza más fina (concurrencia dual-BD); mitigada con patrón probado (UPDATE condicional verificando filas afectadas + reintento) y tests de concurrencia obligatorios.
- Enriquecimiento por join (`created-by-email`, nombres de taxonomía): se hace en projections de Infrastructure (patrón de lecturas de 004); Ticketing sigue sin referenciar tipos de Identity.
- `description` Markdown se muestra como texto plano (D2): deuda de presentación registrada para 011.

## 9. Cobertura de verificación

Criterios `AGENTS.md` §11: spec/plan/tasks enlazados · regla y evento en Domain, casos de uso en Application, repos/contador tras puertos, controllers finos · tests verde + aislamiento tenant + dual-BD · OpenAPI + i18n ES/EN + auditoría + ProblemDetails · sin dependencias nuevas · escenarios OpenSpec satisfechos · deuda de 005 (fixtures + operationIds) cerrada en T8.
