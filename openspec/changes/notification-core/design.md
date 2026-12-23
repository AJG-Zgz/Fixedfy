# Diseño: notification-core (spec 009)

> Decisiones registradas durante la implementación (T1 `5269657`, T2 `0079415`, T3 `67ae5fe`, T4 `30359ac`), coherentes con D1–D7 de `specs/009-notification-core/spec.md`.

## Decision 1 — Modelo de entrega (in-app inmediato, email diferido)

- In-app nace directamente `Sent` (entrega local, `SentAt` = reloj); email nace `Pending` y lo entrega un job posterior. La misma máquina de estados (`Pending → Sent | Failed → Dead`, `MarkRead` idempotente) rige ambos canales. Techo de reintentos: `MaxAttempts=3` — el 3er fallo transita a `Dead` (DLQ persistida, US-3).
- Granularidad: 1 handler MediatR por evento (5 handlers en `Application.Notification/Events`), commit único vía `IUnitOfWork.CommitAsync` (patrón 016). Sin saves de repos.

## Decision 2 — Política de destinatarios (D2) como código puro

`RecipientPolicy` (internal, funciones puras, expuesta a tests con `InternalsVisibleTo`): Assigned → asignado (in-app Sent + email Pending, excluido actor); StateChanged → solo si destino Resolved (Rejected reservado e inalcanzable: la máquina D5 de 007 no lo tiene) a creador+asignado; Commented → creador+asignado excluyendo autor (`is-internal` no cambia destinatarios en v1); Created/AttachmentAdded → asignado si existe (skip sin commit si no). Resolución del creador vía puerto `IIncidentParticipantsLookup` (implementación EF tenant-scoped, JAMÁS `IgnoreQueryFilters`).

## Decision 3 — Feed y propiedad

`ListPagedAsync`/`CountAsync` filtran SIEMPRE `Channel=InApp` + `OrganizationId` + `RecipientUserId` (triple barrera: filtro global + parámetros); paginación portable con ORDER BY `Id`. Los emails viven fuera del feed. Autorización: policy `Authenticated` + ownership en Application (segunda barrera); `Notification:ReadSelf` se materializa como ownership del recipient (sub del JWT), sin permiso nuevo en el catálogo de 003. `MarkRead` idempotente con 404 uniforme (inexistente ≡ ajena ≡ cross-tenant).

## Decision 4 — Job de entrega email (ruta H1 única)

- `EmailNotificationDeliveryRunner` con `ExecuteOnceAsync(ct)` testeable + `IHostedService` en Api (`PeriodicTimer` 30s, patrón existente). Scope del tick ABIERTO durante toda la pasada (fix ObjectDisposed: los servicios internos de EF quedan atados al scope).
- **Cola `Pending|Failed`** (`PendingEmailDeliveryQueue`, ruta H1 única: lectura cross-tenant `IgnoreQueryFilters` + `AsNoTracking`, exenta con FQN exacto en `IgnoreQueryFiltersConventionTests` con test guardián). El techo lo aplica el agregado; Sent/Dead excluidas. (Doc-comment del puerto alineado en `34d09b1`.)
- **Escritura JAMÁS escapa**: el runner re-lee cada fila en un contexto por fila con tenant leído de la fila → `TenantWriteInterceptor` (016) intacto, sin allowlist de escritura. Fila inconsistente (invisible bajo el tenant reclamado) → skip sin escribir, log warning.
- SMTP sin configurar → tick **Skipped fail-closed** (sin quemar reintentos). `SmtpClient` BCL, sin dependencia nueva (MailKit no añadido). Códigos técnicos sin PII (`EmailDelivery.UnresolvedRecipient|IncidentMissing|SmtpFailure|TemplateMissing`); excepciones SMTP logueadas por tipo, jamás mensaje crudo.

## Decision 5 — Idioma y plantillas

Plantillas EmbeddedResource `Templates/{es,en}/notification-assigned.txt` (primera línea = asunto, placeholder `{reference}`; catálogo cerrado: tipo sin plantilla → error técnico explícito). Idioma = `User.PreferredLanguage` (campo nuevo en Identity, default `es`, allowlist es/en en Domain) resuelto por el join del runner; vacío → `Notification:EmailDelivery:DefaultLanguage`; desconocido → renderer pliega a default.

## Decision 6 — Contrato API y contrato web

- Endpoints finos: `GET /api/v1/notifications` (`X-Total-Count`, `?unread` tri-estado con 400), `GET /unread-count`, `POST /{id}/read` (204 idempotente). Enums como strings kebab. `title` del §4 no se expone (read model sin PII; la web compone el texto con i18n).
- ProblemDetails: códigos cortos propios (`NotificationNotFound`, `NotificationInvalidTransition`) con resx ES/EN + paridad testada.
- Web: fixture canónico extendido + `api-client` regenerado (hash determinista, `check:api-client` verde); badge con `refetchInterval` 30s (sin websockets); feed `useInfiniteQuery` + «cargar más»; disclosure a11y (aria-expanded/controls, foco devuelto, no-leído nunca solo-color).

## Decision 7 — Migración neutral

`AddNotifications` + `AddUserPreferredLanguage`: DDL sin `HasColumnType` de proveedor (las anotaciones Npgsql del snapshot rompían el apply en SqlServer — corregido con patrón del fix de T2); `defaultValue: "es"` portable para el backfill. Dual real en ambos motores.

## Verificación aplicada

T5 (independiente): 9 suites Δ=0 vs baseline (offline 33/61/178/205/306/414/417 + dual 60/60 y 141/141), web 620/620 + lint/build/typecheck/api-client/i18n, format sln limpio, cruce semántico de los GWT OK, triage de 8 hallazgos sin bloqueantes (acta en `specs/009-notification-core/tasks.md` T5).
