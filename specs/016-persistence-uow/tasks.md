# Tasks 016: persistence-uow

> Spec: `specs/016-persistence-uow/spec.md` · Plan: `specs/016-persistence-uow/plan.md`
> Marca `[x]` solo con test en verde. Red de seguridad: suites dual existentes (141/141 Api, 46/46 Infra) deben seguir verdes.

## Backend

- [x] T1 — Application: puerto `IUnitOfWork`/`ITransactionScope` + handlers de Ticketing usan el UoW (commit por caso de uso) — commit `bf3c65c`; build 0 warnings; Application.Ticketing.Tests 306/306; format limpio en los 3 proyectos tocados (nota: fallo format local preexistente en `IncidentEndpoints.cs` 687-691, falso positivo de versión SDK local — fichero sin tocar, verde en CI de main)
  - Owner: backend-implementer · Depends: none
  - Scope: `backend/src/Fixedfy.Application.Ticketing/**` (+ `Fixedfy.Application` si el puerto es transversal), tests
  - Acceptance: handlers sin `SaveChangesAsync` de repos (commit vía UoW); fakes de UoW para tests; suites Application verdes.
- [ ] T2 — Infrastructure: `EfUnitOfWork` + `TenantWriteInterceptor` (D4) + pipeline de guardado extraído del repositorio
  - Owner: database-implementer · Depends: T1
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**`, registro DI, tests
  - Acceptance: interceptor cross-tenant/sin-tenant fail-closed (unit + dual ambos motores); contadores con insert condicionado y docs corregidas; repos solo carga/consulta.
- [ ] T3 — Verificación de semántica: suites dual existentes verdes + sin regresión offline completa
  - Owner: database-implementer · Depends: T2
  - Scope: suites
  - Acceptance: Api dual 141/141→(con tests nuevos) · Infra dual 46/46→… · offline completa · format limpio.
- [ ] T4 — Verificación spec↔código (`openspec-verify-change`)
  - Owner: orquestador · Depends: T3
- [ ] T5 — Cierre (sync + archivo + PR)
  - Owner: orquestador · Depends: T4
