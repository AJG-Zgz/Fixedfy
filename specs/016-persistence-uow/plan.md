# Plan 016: persistence-uow

> Spec: `specs/016-persistence-uow/spec.md` · Tareas: `specs/016-persistence-uow/tasks.md`
> Decisiones D1–D6 aprobadas (2026-12-22).

## 1. Bounded contexts

| Contexto | Impacto |
|---|---|
| Ticketing | Handlers 006–008 migran su commit a `IUnitOfWork`; repos solo carga/consulta. |
| Plataforma (transversal) | `EfUnitOfWork` + `TenantWriteInterceptor` en Infrastructure; registro DI. |
| Identity y demás | Sin tocar (specs sucesivas); el interceptor protege también sus entidades si comparten el DbContext. |

## 2. Agregados y reglas

- `IUnitOfWork`/`ITransactionScope` (Application) — contrato mínimo y testeable.
- `TenantWriteInterceptor` (Infrastructure): valida Added/Modified con `OrganizationId` (real o shadow) contra `CurrentTenantId`; sin tenant → fallo. Contadores: insert solo si coincide; documentación corregida.
- Pipeline interno de guardado (estampado de hijas) extraído del repositorio, invocado por el UoW.

## 3. Contrato API

Sin cambios.

## 4. Migraciones

Ninguna (el interceptor opera sobre el modelo actual).

## 5. i18n

Ningún texto nuevo.

## 6. Dependencias

Ninguna (§9).

## 7. Tests

Unit interceptor ≥80% · dual-BD interceptor · suites dual existentes verdes (red de seguridad) · suites offline completas sin regresión · format.

## 8. Riesgos

- El guard de estado y el contador tienen contratos transaccionales sutiles (transacción ambiental, realineación de tracker): la red de seguridad son los tests dual existentes; cualquier cambio semántico es una regresión.
- El interceptor puede destapar escrituras legítimas con tenant distinto (p. ej. seed de plataforma, `DevSeedRunner`): allowlist explícita por ruta de plataforma documentada (patrón H1) si hace falta — decisión del implementador documentada.

## 9. Cobertura de verificación

AGENTS §11: suites verde (dual + offline) · sin SQL de motor · sin cambios HTTP · format · PENDING_DYNAMIC_TEST declarado si algo no corre.
