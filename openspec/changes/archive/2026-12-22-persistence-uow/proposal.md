# Propuesta: persistence-uow (spec 016)

## Por qué

El trabajo con la base de datos usa repositorios, pero el commit vive dentro de `SaveChangesAsync` de los repos y no hay transacciones explícitas testables. Además, la auditoría OWASP de Fase 2 (DB-002/BE-201) demostró que los filtros globales de EF no gobiernan INSERTs: la escritura carece de la barrera de tenant que la lectura tiene. Un `IUnitOfWork` explícito cierra ambas cosas: commit por caso de uso con transacciones testables y el punto natural para el interceptor de escritura fail-closed.

## Qué cambia

- **Puerto `IUnitOfWork`** (Application, DIP): `CommitAsync` por caso de uso + `BeginTransactionAsync` con `ITransactionScope` para rutas transaccionales explícitas.
- **Adopción solo en Ticketing** (14 handlers de 006–008); los demás contextos migran en specs sucesivas.
- **`EfUnitOfWork` + `TenantWriteInterceptor`** (Infrastructure): interceptor fail-closed que valida `OrganizationId` de toda entidad Added/Modified (real o shadow) contra `CurrentTenantId` — sin tenant → rechazar siempre. Contadores: insert solo si coincide; documentación del upsert corregida.
- **Repos solo carga/consulta**: el estampado de hijas se extrae a un pipeline interno invocado por el UoW.
- **Semántica exacta preservada** (guard de estado, contador, 409, eventos tras commit, auditoría): las suites dual existentes son la red de seguridad.

## Fuera de alcance

Migración de los otros 5 bounded contexts · cambios HTTP · Stripe/cuota real · RLS a nivel motor.

## Riesgos

- Contratos transaccionales sutiles (contador, guard): tests dual existentes como red; cualquier cambio semántico es regresión.
- El interceptor puede destapar escrituras de plataforma legítimas: allowlist documentada si hace falta.

## Compatibilidad

Sin cambios HTTP, sin migraciones, sin dependencias nuevas. Reversión: revert del PR.
