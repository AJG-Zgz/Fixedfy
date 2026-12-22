# Spec 016: persistence-uow — Repository + UnitOfWork explícitos (Ticketing)

> **Estado**: APROBADA (2026-12-22, por el usuario; D1–D6 ratificadas). Origen: candidata `specs/016-persistence-uow/CANDIDATE.md` (decisión del usuario 18-12) + hallazgo DB-002/BE-201 del acta de auditoría OWASP Fase 2.
> **Rama**: `feat/specs-016-persistence-uow` (desde `main` `bb80983`).
> **Tamaño**: M.

## 1. Contexto y problema

- Los repositorios de Ticketing exponen commits (`SaveChangesAsync` con lógica interna: estampado de hijas) y no existe un commit explícito por caso de uso.
- **Hallazgo DB-002/BE-201 (auditoría Fase 2)**: los filtros globales de EF **no gobiernan INSERTs**; el upsert de los contadores trata "0 filas" como "ausente" e inserta aunque el tenant del contexto no coincida; no hay validación de escritura contra `CurrentTenantId`. No explotable hoy (los handlers derivan el tenant del JWT), pero es la brecha de defensa en profundidad en escritura.
- **D1 — Alcance**: puerto `IUnitOfWork` + adopción **solo en Ticketing** (14 handlers de 006–008). Los otros contextos migran en specs sucesivas (puerto diseñado reusable).

## 2. Decisiones (D1–D6 aprobadas)

- **D2 — API del UoW**: `Task CommitAsync(CancellationToken)` (commit del caso de uso) + `Task<ITransactionScope> BeginTransactionAsync(CancellationToken)` con `using` para las rutas transaccionales explícitas (contador de round-robin comparte transacción con el commit). Sin magia de dispose; fail si se hace `CommitAsync` fuera de scope con transacción abierta no consumida (documentar).
- **D3 — Implementación**: `EfUnitOfWork` sobre el `DbContext` scoped. El estampado de hijas (sombras `IncidentId`/`OrganizationId`) y el alta de hijas nuevas se extraen a un pipeline interno compartido que invoca el UoW; `EfIncidentRepository` queda solo con carga/consulta (`GetAsync` + hidratación). **Semántica exacta preservada**: guard de estado (`ExecuteUpdate` condicional), contador atómico con transacción ambiental, `409` de concurrencia, eventos publicados tras commit por el pipeline existente.
- **D4 — criterio estrella (DB-002/BE-201)**: `SaveChangesInterceptor` fail-closed — toda entidad `Added`/`Modified` con propiedad `OrganizationId` (real o shadow, incl. `AuditLogRecord` con su contrato actual) debe coincidir con `CurrentTenantId`; **contexto sin tenant → rechazar siempre** (equivalente en escritura al `WHERE FALSE` de lectura). Los contadores corrigen su documentación imprecisa: "0 filas" tras `ExecuteUpdate` distingue "por filtro" (fail) de "por ausente" (insert solo si `CurrentTenantId == organizationId`; si difiere → fallo).
- **D5 — Invariantes intactas**: auditoría (pipeline MediatR), eventos tras commit, filtros de lectura, semántica de errores (409/413/415/422/403) — **red de seguridad: las suites dual existentes (141/141 Api, 46/46 Infra) y offline completas deben seguir verdes**.
- **D6 — Tests nuevos**: interceptor cross-tenant (`Add` con org ≠ tenant → fallo sin persistir), contexto sin tenant → fallo, contador `NextAsync` con tenant del contexto ≠ parámetro → fallo sin crear fila. Dual-BD (Postgres + SQL Server).

## 3. Reglas (Given/When/Then esenciales)

- **US-1 Commit por caso de uso**: Given un handler de Ticketing → When ejecuta su operación → Then persiste vía `IUnitOfWork.CommitAsync` (un solo punto de commit); el resultado observable (HTTP, auditoría, eventos) es idéntico al actual.
- **US-2 Escritura cross-tenant imposible**: Given un caller que estampa `OrganizationId` ajeno (o un contador invocado con parámetro de otra org) → When `CommitAsync` → Then fallo fail-closed sin persistir nada; con contexto sin tenant → fallo siempre.
- **US-3 Transacción explícita**: Given el round-robin → When `NextAsync` + `CommitAsync` dentro del mismo scope transaccional → Then serialización y read-your-own-writes intactos (tests de concurrencia existentes verdes).
- **US-4 Sin regresión**: todas las suites actuales verdes; ningún cambio de contrato HTTP.

## 4. API / contrato

Sin cambios de contrato HTTP. Puerto nuevo en `Fixedfy.Application` (o `Application.Ticketing/Persistence`): `IUnitOfWork { CommitAsync; BeginTransactionAsync }` + `ITransactionScope : IAsyncDisposable { CommitAsync; RollbackAsync }`.

## 5. Tests de aceptación (mínimos)

- Unit interceptor (added/modified/shadow/sin-tenant) ≥80% · dual-BD interceptor (ambos motores) · dual de concurrencia existentes verdes (transition, assign auto/manual, contador) · suites offline completas sin regresión (Api, Application, Infrastructure) · `dotnet format` limpio.

## 6. i18n / auditoría / OSS

Sin textos nuevos de usuario · sin cambios en auditoría · sin dependencias nuevas (§9).

## 7. Fuera de alcance

Migración de Identity/File/Notification/Reporting/Billing al UoW (specs sucesivas) · cambios HTTP · Stripe/cuota real · RLS a nivel motor (débito v1.1).
