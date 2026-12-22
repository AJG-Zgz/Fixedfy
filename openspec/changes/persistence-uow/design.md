# Diseño: persistence-uow (spec 016)

> Decisiones registradas durante la implementación (T1 `bf3c65c`, T2 `2a9a17d`), coherentes con D1–D6 de `specs/016-persistence-uow/spec.md`.

## Decision 1 — Ubicación del puerto (DIP transversal)

`IUnitOfWork`/`ITransactionScope` viven en `backend/src/Fixedfy.Application/Persistence/IUnitOfWork.cs` (proyecto transversal), no en `Application.Ticketing`: están diseñados para adopción gradual de los demás bounded contexts (D1) sin nueva referencia. Ticketing los consume por referencia de proyecto existente.

## Decision 2 — Commit por caso de uso vía pipeline compartido

- `TicketingSavePipeline` (Infrastructure, nuevo) concentra el guardado: estampado de hijas de la raíz `Incident` (sombras `IncidentId`/`OrganizationId`), `SaveChanges`, rollback ambiental ante cualquier fallo, traducción de unicidad (incidente → `ReferenceConflictException`; taxonomía → tipadas) y commit de la transacción ambiente si la abrió otra pieza.
- `EfUnitOfWork.CommitAsync` delega en el pipeline y falla (`InvalidOperationException`) si hay un scope `BeginTransactionAsync` abierto sin consumir.
- `EfIncidentRepository.SaveChangesAsync` queda como delegación de 1 línea al pipeline (el método del puerto se conserva por los fakes de tests de Application; sin callers de handler — verificado con grep: 0 `SaveChangesAsync` de repos en `Application.Ticketing`).

## Decision 3 — Transacción explícita solo donde hay ventana multi-escritura (D2)

- Solo `AssignIncidentCommand` abre scope: `await using var scope = BeginTransactionAsync` tras la guarda de permisos, cubriendo pool/round-robin + dominio + guard de asignación; rollback explícito en cada rama de fallo; `scope.CommitAsync` único antes de publicar eventos (eventos tras commit intactos).
- `TransitionIncidentCommand` no abre scope: su guard condicional es una sola sentencia `ExecuteUpdate` (sin ventana multi-escritura).

## Decision 4 — Único punto de commit

`EfIncidentAssigneeGuard` ELIMINA su bloque de commit interno (regresión latente detectada y corregida en 017 BE-INTEG-01): el commit es exclusivo del scope/UoW. Los contadores (`EfAssignmentCounter`, `EfReferenceCounter`) conservan apertura idempotente (encuentran la transacción del scope → no-op) y añaden fail-fast contexto↔parámetro (`TenantWriteViolationException`) antes de abrir transacción/UPDATE/upsert — cierre de DB-002/BE-201.

## Decision 5 — Interceptor de escritura fail-closed (criterio estrella D4)

- `TenantWriteInterceptor` (`SaveChangesInterceptor` registrado en las opciones DI del `AddDbContext`, no en `OnConfiguring`): valida toda entidad `Added`/`Modified` con `OrganizationId` real o shadow (incl. VO con conversión) contra `CurrentTenantId` resuelto desde el propio `eventData.Context` (misma fuente que los filtros globales). Difiere o null → `TenantWriteViolationException` (rechaza el SaveChanges completo, no silencioso). Contexto sin tenant → rechaza todo Added/Modified.
- **Allowlist bootstrap (patrón H1, estrecha y documentada)**: entidad `Added` cuya org coincide con una `Organization` Added en el mismo lote (provisioning anónimo de tenant + seed `DevSeedRunner`). No ampara `Modified` ni filas sobre organizaciones preexistentes.
- **`AuditLogRecord`**: conserva su contrato actual (002): `TenantId` nullable — null permitida (login/retención); si ambos resueltos, deben coincidir.
- Entidades sin propiedad de tenant (p. ej. `RefreshToken`) fuera del criterio (por diseño D4).
- Alcance honesto: protege contextos resueltos por DI (vía producción); los contextos manuales de seed/tests montan sus propias opciones (documentado en el XML del interceptor).

## Decision 6 — Contratos de scope/UoW (testabilidad)

`BeginTransactionAsync` falla si ya hay scope abierto o transacción ambiente de otra pieza; dispose de scope sin consumir → rollback (jamás confirma); dispose del UoW jamás confirma. El interceptor protege también Identity/File (comparten DbContext) sin migrar sus handlers (fuera de alcance D1).

## Verificación aplicada

Unit SQLite (interceptor + UoW) + dual real ambos motores (nuevos 8 dual de Infra) + suites baseline intactas (Application 306/306, Infra offline 379/379, Api offline 384/384, dual 54/54 y 141/141) — informe T3 (verificación independiente, Δ=0).
