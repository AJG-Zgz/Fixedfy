# Tareas: notification-core (spec 009)

> Espejo de `specs/009-notification-core/tasks.md` (T1–T7).

- [x] T1 Domain + Application.Notification: agregado `Notification` + consumidores de eventos (política D2) + `IUnitOfWork` (commit `5269657`; 94 tests, cobertura ≥88%)
  - Owner: backend-implementer · Depends: none
  - Acceptance: unit verdes (reglas, política, exclusión de actor)
- [x] T2 Infrastructure: EF `Notification` + migración + `SmtpEmailSender` + plantillas es/en + reintentos→Dead (commit `0079415`; offline 413/413, dual 60/60 ambos motores)
  - Owner: database-implementer · Depends: T1
  - Acceptance: dual verde; 3 fallos → Dead; idioma por `PreferredLanguage`; sin PII en logs
- [x] T3 Api: endpoints feed/unread-count/read + ownership + Swagger + PATCH `PreferredLanguage` (commit `67ae5fe`; Api offline 417/417, dual 60/60+141/141)
  - Owner: backend-implementer · Depends: T2
  - Acceptance: ownership, cross-tenant/cross-user negativos, idempotencia
- [x] T4 Web: campana + feed + badge + i18n ES/EN (commit `30359ac`; 620/620 tests, cobertura 94%, api-client sin drift)
  - Owner: web-implementer · Depends: T3
  - Acceptance: Vitest+RTL verdes, sin `any`, api-client regenerado
- [x] T5 Verificación de flujo completo + suites sin regresión (verificación independiente: Δ=0 en 9 suites, cruce semántico OK, triage de 8 hallazgos sin bloqueantes)
  - Owner: database-implementer · Depends: T3, T4
  - Acceptance: dual + offline verdes; format; license-check
- [x] T6 Verificación spec↔código (`openspec-verify-change`) — 0 críticos/0 warnings; 4/4 reqs + 7/7 escenarios con evidencia; design.md creado con decisiones reales T1-T4; validate limpio; 2 sugerencias DEFERRED (guard fixture móvil, UI perfil)
  - Owner: orquestador · Depends: T5
- [x] T7 Cierre (PR + merge + sync + archivo) — PR #16 mergeada con squash (CI 8/8)
  - Owner: orquestador · Depends: T6
