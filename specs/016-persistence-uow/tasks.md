# Tasks 016: persistence-uow

> Spec: `specs/016-persistence-uow/spec.md` · Plan: `specs/016-persistence-uow/plan.md`
> Marca `[x]` solo con test en verde. Red de seguridad: suites dual existentes (141/141 Api, 46/46 Infra) deben seguir verdes.

## Backend

- [x] T1 — Application: puerto `IUnitOfWork`/`ITransactionScope` + handlers de Ticketing usan el UoW (commit por caso de uso) — commit `bf3c65c`; build 0 warnings; Application.Ticketing.Tests 306/306; format limpio en los 3 proyectos tocados (nota: fallo format local preexistente en `IncidentEndpoints.cs` 687-691, falso positivo de versión SDK local — fichero sin tocar, verde en CI de main)
  - Owner: backend-implementer · Depends: none
  - Scope: `backend/src/Fixedfy.Application.Ticketing/**` (+ `Fixedfy.Application` si el puerto es transversal), tests
  - Acceptance: handlers sin `SaveChangesAsync` de repos (commit vía UoW); fakes de UoW para tests; suites Application verdes.
- [x] T2 — Infrastructure: `EfUnitOfWork` + `TenantWriteInterceptor` (D4) + pipeline de guardado extraído del repositorio — commit `2a9a17d`; build 0 warnings; Infra offline 379/379 (+24 nuevos), dual 54/54 (46+8) ambos motores; Application 306/306; Api offline 384/384; dual Api 141/141; guard sin commit interno; contadores fail-fast DB-002; contenedores efímeros eliminados y credenciales borradas
  - Owner: database-implementer · Depends: T1
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**`, registro DI, tests
  - Acceptance: interceptor cross-tenant/sin-tenant fail-closed (unit + dual ambos motores); contadores con insert condicionado y docs corregidas; repos solo carga/consulta.
- [x] T3 — Verificación de semántica: suites dual existentes verdes + sin regresión offline completa — verificación independiente (sesión nueva): offline 306/306 + 379/379 + 384/384 (Δ=0 vs baseline); dual 54/54 Infra + 141/141 Api ambos motores; format limpio en los 4 proyectos tocados; cruce semántico OK (repo sin save, guard sin commit, contadores fail-fast, interceptor D4, 0 mezclas de flavors); contenedores y credenciales limpiados; 0 defectos
  - Owner: database-implementer · Depends: T2
  - Scope: suites
  - Acceptance: Api dual 141/141→(con tests nuevos) · Infra dual 46/46→… · offline completa · format limpio.
- [ ] T4 — Verificación spec↔código (`openspec-verify-change`)
  - Owner: orquestador · Depends: T3
- [x] T5 — Cierre (sync + archivo + PR) — PR #15 mergeada con squash (`main` `83962c3`, CI 8/8); cambio archivado como `openspec/changes/archive/2026-12-22-persistence-uow`; spec principal `openspec/specs/persistence-uow/` sincronizada (`d7d3df7`)
  - Owner: orquestador · Depends: T4
