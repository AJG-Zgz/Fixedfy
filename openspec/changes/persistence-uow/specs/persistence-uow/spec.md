# Delta de especificación: persistence-uow

## Purpose

Commit explícito por caso de uso vía `IUnitOfWork`, transacciones testables, y barrera de tenant en escritura (interceptor fail-closed) cerrando el hueco DB-002/BE-201 — sin cambios de contrato HTTP y preservando la semántica transaccional existente.

## ADDED Requirements

### Requirement: Commit explícito por caso de uso vía UnitOfWork

El sistema SHALL proveer el puerto `IUnitOfWork` (Application) con `CommitAsync` y `BeginTransactionAsync`/`ITransactionScope`, implementado sobre el `DbContext` en Infrastructure, y los handlers de Ticketing SHALL persistir exclusivamente vía el UoW (los repositorios quedan solo con carga/consulta), preservando el resultado observable (HTTP, auditoría, eventos tras commit) y la semántica transaccional exacta del guard de estado y del contador de round-robin.

#### Scenario: Commit por caso de uso
- **GIVEN** cualquier handler de Ticketing
- **WHEN** ejecuta su operación
- **THEN** persiste vía `CommitAsync` (un solo punto de commit); el resultado HTTP, la auditoría y los eventos son idénticos al comportamiento previo

#### Scenario: Transacción explícita del round-robin
- **GIVEN** una asignación `auto`
- **WHEN** el contador incrementa y el caso de uso persiste
- **THEN** comparten la misma transacción (read-your-own-writes y serialización intactos); los tests de concurrencia existentes siguen en verde

### Requirement: Barrera de tenant en escritura (interceptor fail-closed)

El sistema SHALL validar en `SaveChanges` toda entidad `Added`/`Modified` con propiedad `OrganizationId` (real o shadow): si el contexto tiene tenant, el valor SHALL coincidir con `CurrentTenantId` (si no → fallo sin persistir nada); si el contexto NO tiene tenant, SHALL rechazar siempre la escritura (equivalente al `WHERE FALSE` de lectura); y los contadores SHALL solo insertar filas nuevas cuando el tenant del contexto coincida con el parámetro, con documentación que distinga "0 filas por filtro" de "0 filas por fila ausente".

#### Scenario: Escritura cross-tenant rechazada
- **GIVEN** un caller que estampa `OrganizationId` ajeno al tenant del contexto
- **WHEN** `CommitAsync`
- **THEN** fallo fail-closed sin persistir nada

#### Scenario: Contexto sin tenant
- **GIVEN** un contexto sin tenant resuelto
- **WHEN** cualquier escritura
- **THEN** fallo siempre (jamás «todas las filas»)

#### Scenario: Contador con parámetro ajeno
- **GIVEN** `NextAsync(orgB)` invocado con contexto del tenant A
- **WHEN** el upsert no encuentra fila
- **THEN** fallo sin crear la fila de B

### Requirement: Sin regresión de semántica transaccional

El sistema SHALL mantener verdes las suites dual y offline existentes (transition/assign paralelos, contador round-robin, guard de estado, RGPD export/delete, aislamiento cross-tenant) tras la adopción del UoW, con `dotnet format` limpio y sin dependencias nuevas.

#### Scenario: Red de seguridad
- **GIVEN** las suites dual (Api 141/141, Infrastructure 46/46) y offline completas del baseline
- **WHEN** se adopta el UoW y el interceptor
- **THEN** todas siguen en verde (más los tests nuevos del interceptor)
