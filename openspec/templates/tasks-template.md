# Tareas

## Diseño y contratos
- [ ] ARCH-01 <tarea>
  - Owner: technical-architect
  - Depends on: none
  - Scope: <paths/componentes>
  - Acceptance: <criterio>

- [ ] SEC-01 <tarea de seguridad>
  - Owner: security-architect
  - Depends on: ARCH-01
  - Scope: <paths/componentes>
  - Acceptance: <criterio>

## Persistencia
- [ ] DB-01 <tarea>
  - Owner: database-implementer
  - Depends on: <IDs>
  - Scope: <paths/componentes>
  - Acceptance: <criterio>
  - Tests: <pruebas>

## Backend
- [ ] BE-01 <tarea>
  - Owner: backend-implementer
  - Depends on: <IDs>
  - Scope: <paths/componentes>
  - Acceptance: <criterio>
  - Tests: <pruebas>

## Web
- [ ] WEB-01 <tarea>
  - Owner: web-implementer
  - Depends on: <IDs>
  - Scope: <paths/componentes>
  - Acceptance: <criterio>
  - Tests: <pruebas>

## Móvil
- [ ] MOB-01 <tarea>
  - Owner: mobile-implementer
  - Depends on: <IDs>
  - Scope: <paths/componentes>
  - Acceptance: <criterio>
  - Tests: <pruebas>

## Verificación y auditoría
- [ ] TEST-01 <pruebas de integración/seguridad>
  - Owner: development-orchestrator
  - Depends on: <IDs>
  - Acceptance: resultados adjuntos al informe del cambio

- [ ] AUD-01 <auditoría OWASP de los componentes afectados>
  - Owner: owasp-security-coordinator
  - Depends on: TEST-01
  - Acceptance: hallazgos triados y críticos corregidos o excepción humana documentada
