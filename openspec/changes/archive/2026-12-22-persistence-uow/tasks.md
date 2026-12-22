# Tareas: persistence-uow (spec 016)

> Espejo de `specs/016-persistence-uow/tasks.md` (T1–T5). Red de seguridad: suites dual existentes (141/141 Api, 46/46 Infra) verdes.

- [x] T1 Application: puerto `IUnitOfWork`/`ITransactionScope` + handlers de Ticketing con commit vía UoW (commit `bf3c65c`; 306/306 tests Application)
  - Owner: backend-implementer · Depends: none
  - Acceptance: handlers sin save de repos; fakes de UoW; suites Application verdes.
- [x] T2 Infrastructure: `EfUnitOfWork` + `TenantWriteInterceptor` (fail-closed) + pipeline de guardado extraído; contadores corregidos (commit `2a9a17d`; dual 54/54 Infra + 141/141 Api)
  - Owner: database-implementer · Depends: T1
  - Acceptance: interceptor unit + dual (cross-tenant/sin-tenant); insert condicionado; repos solo lectura.
- [x] T3 Verificación de semántica: suites dual + offline completas sin regresión (verificación independiente: Δ=0 vs baseline en 5 suites; cruce semántico OK)
  - Owner: database-implementer · Depends: T2
  - Acceptance: dual existentes verdes + tests nuevos del interceptor; format limpio.
- [x] T4 Verificación spec↔código (`openspec-verify-change`) — 0 críticos; 3/3 reqs + 6/6 escenarios con evidencia; design.md creado con decisiones reales T1/T2; validate passed (1 warning cosmético texto >500 chars); sugerencias: queries de semilla perezosa con CommitAsync (inocuo)
  - Owner: orquestador · Depends: T3
- [ ] T5 Cierre (sync + archivo + PR)
  - Owner: orquestador · Depends: T4
