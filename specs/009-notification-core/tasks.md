# Tasks 009: notification-core

> Spec: `specs/009-notification-core/spec.md` · Plan: `specs/009-notification-core/plan.md`
> Marca `[x]` solo con test en verde. Máx 3 subagentes simultáneos.

## Backend

- [x] T1 — Domain + Application.Notification: agregado `Notification` (reglas de estado) + consumidores de los 5 eventos (política D2) + `IUnitOfWork` (patrón 016) — commit `5269657`; build 0 warnings; Domain 33/33 (cobertura 88.9% líneas/95% ramas), Application 61/61 (96.7%/98.4%); format limpio; decisiones: in-app nace Sent, email Pending (T2 lo entrega), 3er fallo→Dead (US-3), feed solo InApp, lookup `IIncidentParticipantsLookup` para creador, Rejected reservado (máquina 007 no lo tiene)
  - Owner: backend-implementer · Depends: none
  - Scope: `backend/src/Fixedfy.Domain.Notification/**`, `backend/src/Fixedfy.Application.Notification/**`, sln, tests unit (reglas, política, exclusión de actor)
  - Acceptance: unit verdes; eventos → notificaciones in-app Pending con destinatarios correctos; sin referencia a Billing; sin PII en payloads
- [x] T2 — Infrastructure: EF `Notification` (filtro global) + migración `AddNotifications` + `SmtpEmailSender` + plantillas es/en + entrega con reintentos→Dead — commit `0079415`; offline Infra 413/413 (+34 netos), Api offline 384/384 (Δ=0); dual 60/60 (29 pg + 31 mssql, +6 nuevos de 009) y Api dual 141/141; format limpio ×3; decisiones: sin dependencia nueva (SmtpClient BCL), `PendingEmailDeliveryQueue` allowlist H1 con test guardián (solo lectura; escritura por fila con tenant de la fila), job con scope abierto por pasada, cola `Pending|Failed` (techo por agregado; desviación documentada del texto del puerto T1), snapshot/Designer neutralizados (sin `HasColumnType` de Npgsql — fix dual SqlServer), SMTP sin configurar → tick Skipped sin quemar reintentos; contenedores efímeros eliminados
  - Owner: database-implementer · Depends: T1
  - Scope: `backend/src/Fixedfy.Infrastructure/**`, migración, DI, tests unit + dual
  - Acceptance: dual-BD verde; 3 fallos → `Dead`; idioma según `PreferredLanguage`; email sin PII en logs
- [x] T3 — Api: endpoints feed/unread-count/read + ownership + Swagger + `PreferredLanguage` en perfil (PATCH) — commit `67ae5fe`; build 0 warnings; Api offline 417/417 (+33), Infra offline 414/414, Domain.Identity 178/178 (+9), Application.Identity 205/205, Ticketing 306/306; dual real 60/60 + 141/141 (migración `AddUserPreferredLanguage` aplicada en ambos motores, neutral sin `HasColumnType`); format sln completo limpio; `title` del feed no expuesto (read model T1 sin PII — sin cambio en Application); enums kebab-case; hosted service registrado siempre con gate fail-closed en el runner; appsettings Smtp (MailHog dev) + README §7.1
  - Owner: backend-implementer · Depends: T2
  - Scope: `backend/src/Fixedfy.Api/**`, tests Api (ownership, cross-tenant negativo, idempotencia read)
  - Acceptance: endpoints RFC7807; aislamiento cross-user/tenant; Swagger actualizado
- [x] T4 — Web: campana + feed + badge (React Query + api-client regenerado + i18n ES/EN) — commit `30359ac`; tests 620/620 (28 nuevos del feature), cobertura global 94.4% stmts (feature ≥87%), lint/typecheck/build/check:api-client (hash sincronizado)/check i18n CI 9.2 en verde; decisiones: refetchInterval 30s badge, useInfiniteQuery + «cargar más», disclosure a11y completo, 404 tolerado con invalidación real; nota: fixture móvil diverge del web (sin guardián que compare) — reportado para spec móvil; selector de idioma en perfil NO entra (no existe página de perfil — muelle PATCH queda tipado para spec sucesiva); zod de respuestas omitido (repo solo usa zod en formularios)
  - Owner: web-implementer · Depends: T3
  - Scope: `frontend-web/**` (features/notifications), tests Vitest+RTL
  - Acceptance: badge con unread-count, marcar leída, sin `any`, i18n ES/EN
- [x] T5 — Verificación de flujo completo (evento → notificación → email fake) + suites completas sin regresión — verificación independiente: build 0 warnings; 9 suites = baseline (offline 33/61/178/205/306/414/417 + dual 60/60 y 141/141 ambos motores); web 620/620 + lint/typecheck/build/api-client/i18n verdes; format sln exit 0; cruce semántico GWT OK (política D2, email solo Assigned, techo 3→Dead, triple barrera feed, read idempotente, idioma por perfil, sin PII, sin Billing); doc-comment del puerto alineado (`34d09b1`); triage: (a) fix aplicado · (b) ACCEPTED payload sin PII · (c) DEFERRED guard fixture móvil → spec push · (d) ACCEPTED patrón repo · (e) DEFERRED UI perfil → spec sucesiva · (f) ACCEPTED documentado (preferencia sin PII/autorización) · (g) FALSE_POSITIVE (reservada defensiva) · (h) ACCEPTED (D2 literal); contenedores y runsettings limpiados
  - Owner: database-implementer · Depends: T3, T4
  - Acceptance: dual + offline verdes; format; license-check si dependencia nueva
- [x] T6 — Verificación spec↔código (`openspec-verify-change`) — 0 críticos; 4/4 reqs + 7/7 escenarios; design.md creado (decisiones reales T1-T4); validate limpio
  - Owner: orquestador · Depends: T5
- [x] T7 — Cierre (PR + merge + sync + archivo) — PR #16 mergeada con squash (CI 8/8, dual 3m52s); `main` `3104959`
  - Owner: orquestador · Depends: T6
