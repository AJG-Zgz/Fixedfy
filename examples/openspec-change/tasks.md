# Tareas

## Diseño
- [ ] ARCH-01 Confirmar modelo de identidad, permisos, tenant y contratos.
  - Owner: technical-architect
  - Depends on: none
  - Acceptance: diagrama/decisiones y paths reales documentados para el cambio
- [ ] SEC-01 Revisar amenazas y mapear requisitos OWASP confirmados.
  - Owner: security-architect
  - Depends on: ARCH-01
  - Acceptance: escenarios de abuso y requisitos verificables definidos

## Persistencia
- [ ] DB-01 Revisar/implementar relaciones y restricciones para roles, permisos y tenant.
  - Owner: database-implementer
  - Depends on: ARCH-01, SEC-01
  - Acceptance: relaciones y constraints preservan integridad tenant
  - Tests: integración con intentos de relación/consulta cross-tenant

## Backend
- [ ] BE-01 Implementar contexto confiable de usuario y tenant.
  - Owner: backend-implementer
  - Depends on: ARCH-01, DB-01
  - Acceptance: el cliente no puede fijar libremente el tenant efectivo
  - Tests: tenant spoofing denegado
- [ ] BE-02 Aplicar autorización en Commands, Queries y recursos.
  - Owner: backend-implementer
  - Depends on: BE-01
  - Acceptance: acceso denegado cuando falta permiso o tenant válido
  - Tests: acceso horizontal/vertical y cross-tenant

## Clientes
- [ ] WEB-01 Adaptar UI web a permisos devueltos por API sin confiar en ellos como autorización.
  - Owner: web-implementer
  - Depends on: contrato API confirmado
  - Acceptance: UI presenta capacidades permitidas; API sigue siendo autoridad
- [ ] MOB-01 Adaptar UI móvil a permisos y estados de sesión.
  - Owner: mobile-implementer
  - Depends on: contrato API confirmado
  - Acceptance: datos y tokens no se exponen innecesariamente

## Verificación
- [ ] TEST-01 Ejecutar pruebas funcionales, integración y negativas.
  - Owner: development-orchestrator
  - Depends on: BE-02, WEB-01, MOB-01
  - Acceptance: resultados registrados; no quedan regresiones conocidas
- [ ] AUD-01 Ejecutar auditoría OWASP transversal.
  - Owner: owasp-security-coordinator
  - Depends on: TEST-01
  - Acceptance: hallazgos triados y críticos resueltos o formalmente exceptuados
