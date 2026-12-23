Closes specs/009-notification-core

## Resumen
- Nuevo bounded context Notification: `Fixedfy.Domain.Notification` (agregado `Notification`: Pending->Sent|Failed->Dead, MarkRead idempotente, techo 3 fallos->Dead) + `Fixedfy.Application.Notification` (5 consumidores MediatR con politica D2, lookup de participantes, casos de lectura).
- Canal in-app persistido (feed) + canal email SMTP con job de entrega (backoff, 3 fallos->Dead/DLQ), plantillas i18n ES/EN segun `User.PreferredLanguage` (nuevo campo + PATCH /api/v1/me).
- Migraciones EF neutrales dual: `AddNotifications` + `AddUserPreferredLanguage`.
- API: GET /api/v1/notifications (X-Total-Count, filtro unread), GET /unread-count, POST /{id}/read (idempotente) — ownership estricto.
- Web: campana + feed + badge (api-client regenerado, i18n ES/EN paridad exacta, a11y disclosure).
- Seguridad: ruta H1 unica documentada con test guardian (cola del job, solo lectura; escritura por fila con tenant de la fila — interceptor 016 intacto), sin PII en eventos/logs/plantillas, ProblemDetails ES/EN.

## Verificacion
- Offline: Domain.Notification 33/33 · Application.Notification 61/61 · Domain.Identity 178/178 · Application.Identity 205/205 · Ticketing 306/306 · Infra 414/414 · Api 417/417 (Delta=0 vs baseline)
- Dual real ambos motores: Infra 60/60 · Api 141/141 (migraciones nuevas aplicadas en Postgres + SQL Server)
- Web: 620/620 tests, cobertura 94.4%, lint/typecheck/build/check-api-client/i18n CI en verde
- dotnet format sln limpio · Verificacion independiente (T5): cruce semantico OK, 0 defectos funcionales
- openspec-verify-change (T6): 0 criticos, 4/4 reqs + 7/7 escenarios

## Checklist
- [x] Spec + plan + tasks enlazados (specs/009-notification-core)
- [x] Tests dual-BD + aislamiento tenant (feed triple barrera + cross-tenant negativos)
- [x] i18n ES/EN (plantillas es/en + 26 keys web + resx paridad)
- [x] Sin dependencias nuevas (SmtpClient BCL) · sin cambios en Ticketing
