# Candidata 016: persistence-uow — Normalización Repository + UnitOfWork

> **Estado**: CANDIDATA — registrada 2026-12-18 a petición del usuario. NO especificada todavía; no ejecutar hasta cerrar 007.
> **Nota**: la entrada equivalente en `docs/roadmap-mvp.md` §5.1 queda pendiente de edición por el usuario (permiso de docs/ denegado al orquestador).

## Motivación (usuario, 2026-12-18)

El usuario revisó el código de T3 (007) y quiere usar el patrón **Repository + UnitOfWork** de forma explícita y uniforme en el trabajo con la base de datos.

## Estado actual (lo que ya existe — aclaración importante)

- **Repository ya está en uso**: todos los accesos van por puertos en Application (`IIncidentRepository`, `IAgentPoolResolver`, `IIncidentStatusGuard`, …) implementados en Infrastructure (`Ef*`). `DbContext` prohibido en Api/Application (AGENTS §2) y verificado.
- Lo que falta es **UnitOfWork explícito**: hoy el commit pasa por métodos de repositorio (`SaveAsync` del repo) y hay lógica transaccional dispersa (contador con transacción ambiental en `EfAssignmentCounter`, guard con `ExecuteUpdate`).

## Alcance previsto (a definir en la spec)

- Puerto `IUnitOfWork` (Application, DIP) implementado sobre el `DbContext` en Infrastructure: `SaveChangesAsync` + gestión de transacciones (commit por caso de uso; begin/commit/rollback testable).
- Repos quedan solo con carga/consulta; el commit sale de los repos hacia el UoW.
- Migración gradual de todos los handlers de los 6 bounded contexts (Ticketing, Identity & Tenancy, Notification, File, Reporting, Billing).
- Invariantes que NO cambian: interceptor de auditoría, filtros tenant, un agregado por transacción (AGENTS §2), sin `DbContext` en Application/Api, sin SQL de motor, dual-BD.

## Decisión de planificación (2026-12-18)

- **Ejecutar tras fusionar 007** (elegido por el usuario entre: spec tras 007 / interrumpir 007 / solo especificar).
- Alcance **incremental**: Ticketing primero (contexto más caliente), resto por contexto en specs/PRs separadas.
- Requiere spec propia con protocolo §1 (GWT, plan, tasks) antes de codificar; ganancia principal: uniformidad y testabilidad, no capacidad nueva (EF ya es UoW de facto y la regla es un agregado por transacción).
- Riesgo conocido a documentar en la spec: las transacciones ambientales compartidas del contador (006/007) y el guard deben conservar su semántica exacta bajo el nuevo UoW (tests dual-BD de concurrencia existentes como red de seguridad).
