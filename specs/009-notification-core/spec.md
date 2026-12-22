# Spec 009: notification-core — Notificaciones in-app + email por eventos de Ticketing

> **Estado**: APROBADA (2026-12-22, por el usuario; D1–D7 ratificadas).
> **Rama**: `feat/specs-009-notification-core` (desde `main` `bb56a14`).
> **Tamaño**: L.

## 1. Contexto

- **Bounded context**: Notification (nuevo: `Fixedfy.Domain.Notification` + `Fixedfy.Application.Notification`).
- **Problema / motivación**: los 5 eventos de dominio de Ticketing (`IncidentCreated`, `IncidentStateChanged`, `IncidentAssigned`, `IncidentCommented`, `IncidentAttachmentAdded`) se publican tras commit vía MediatR desde 006–008 y no tienen consumidores. El roadmap (README §Notification) exige avisos; §7 de AGENTS fija canales (`IEmailSender` SMTP/SendGrid, `IPushSender` Expo), plantillas i18n `Infrastructure/Templates/{es,en}/`, reintentos con backoff + DLQ y "no enviar PII sensible en push".
- **Fuera de alcance**: push móvil Expo (spec sucesiva) · SLA watchers/escalation (spec propia, requiere `SlaPolicy`) · digest · `QuotaExceeded` → Notification (llega con billing) · preferencias granulares por tipo de evento.

## 2. Actores y permisos

| Actor | Permiso requerido | Notas |
|---|---|---|
| Usuario autenticado | `Notification:ReadSelf` (ownership: `RecipientUserId == userId` del JWT) | Lectura de su feed; nunca solo rol string |
| Sistema (post-commit) | — | Handler MediatR escribe notificaciones del evento |

## 3. Historias de usuario (Given/When/Then)

### US-1: Notificación in-app por asignación
- **Given** un incidente asignado (manual o round-robin) a un agente
- **When** el evento `IncidentAssigned` se publica tras commit
- **Then** se crea 1 `Notification` in-app `Pending→Sent` para el asignado (excluido el actor); visible en su feed y con `unread_count` incrementado

### US-2: Notificación in-app a creador/asignado por transición y comentario
- **Given** una transición a `Resolved`/`Rejected` (o un comentario nuevo)
- **When** el evento se publica tras commit
- **Then** se crea in-app para creador y asignado (excluido el autor del evento); `Commented` no incluye el cuerpo del comentario

### US-3: Email al asignado
- **Given** un evento `IncidentAssigned` y el asignado con email válido
- **When** el handler de entrega procesa la notificación
- **Then** envía email con plantilla en el idioma preferido del destinatario (`PreferredLanguage`, default `es`); con 3 fallos → `Status=Dead` (DLQ) y la respuesta HTTP original intacta

### US-4: Feed y marca de lectura
- **Given** un usuario con notificaciones
- **When** consulta `GET /api/v1/notifications?unread=true` y luego `POST /api/v1/notifications/{id}/read`
- **Then** obtiene paginación `X-Total-Count`, solo las propias (aislamiento cross-tenant y cross-user), y su `unread_count` baja

### US-5: Aislamiento multi-tenant
- **Given** notificaciones de tenant A y B
- **When** el usuario de A consulta su feed
- **Then** jamás ve notificaciones de B (filtro global EF + ownership; escrituras protegidas por `TenantWriteInterceptor` de 016)

## 4. Contrato API

### `GET /api/v1/notifications`
- **Query**: `?page&pageSize` (paginación), `?unread=true|false`
- **Response 200**: `{ items: [{ id, type, channel, incidentId?, reference?, title?, status, readAt?, occurredAt }], ... }` + `X-Total-Count`
- **Errores**: `401/403`

### `GET /api/v1/notifications/unread-count`
- **Response 200**: `{ count }` (para badge)

### `POST /api/v1/notifications/{id}/read`
- **Response 204** · **Errores**: `404` (ajena/inexistente) · `409` (ya leída → idempotente: 204)

## 5. Reglas de dominio y cuotas

- **Agregado raíz**: `Notification { Id, OrganizationId, RecipientUserId, Type, Channel (InApp/Email), Status (Pending/Sent/Failed/Dead), Attempts, LastErrorCode?, IncidentId?, PayloadRef?, OccurredAt, SentAt?, ReadAt? }`. Transición de estado con reglas en Domain (`MarkSent`, `MarkFailed(attempts, code)`, `MarkDead`, `MarkRead` idempotente).
- **Política de destinatarios (D2)**: `Assigned` → asignado (in-app + email) · `StateChanged` a Resolved/Rejected → creador + asignado (in-app) · `Commented` → creador + asignado, excluido autor (in-app) · `Created`/`AttachmentAdded` → asignado si existe (in-app). Excluir siempre al actor causal.
- **Cuotas**: no aplica (no cuenta contra `Plan`); el aviso de `QuotaExceeded` queda para billing.
- **Eventos emitidos**: ninguno nuevo (Notification es consumidor terminal en v1).

## 6. Multi-tenancy, seguridad y auditoría

- Filtro global por `OrganizationId` + ownership `RecipientUserId`; test negativo cross-tenant y cross-user.
- **PII**: el email del destinatario jamás en logs (Serilog solo `notificationId`); asunto/cuerpo sin contenido sensible (sin cuerpo de comentario, sin nombre de fichero — solo `reference` + tipo de evento, ya sin PII por diseño 006–008).
- **Auditoría**: escrituras de `Notification` cubiertas por `TenantWriteInterceptor` (016); no se audit diff (ruido) — decisión documentada.

## 7. i18n keys (ES/EN)

| Key | ES | EN |
|---|---|---|
| `notification.assigned.subject` | Asignación de incidencia {reference} | Incident {reference} assigned to you |
| `notification.state.subject` | Incidencia {reference}: {action} | Incident {reference}: {action} |
| `notification.comment.subject` | Nuevo comentario en {reference} | New comment on {reference} |
| web (feed/badge/campana) | `notifications.title`, `notifications.empty`, `notifications.markRead`, … | … |

Plantillas email: `backend/src/Fixedfy.Infrastructure/Templates/{es,en}/*.md` o `.txt` con placeholders. CI falla si falta traducción (§8).

## 8. Tests de aceptación

- [ ] 1 test por GWT (US-1..US-5), naming `Method_Scenario_Expected`
- [ ] Aislamiento multi-tenant + cross-user (negativos)
- [ ] Dual-BD (PostgreSQL + SQL Server) para repositorio/migración de Notification
- [ ] Reintentos email: 3 fallos → `Dead` (unit con fake de reloj/`IEmailSender`)
- [ ] Idioma de plantilla según `PreferredLanguage` (es/en)
- [ ] Cobertura ≥80% Domain/Application Notification

## 9. Notas para plan.md

- **Áreas afectadas**: backend/ (nuevos proyectos Domain.Notification + Application.Notification; Infrastructure: repositorio, `SmtpEmailSender` (SMTP configurable; MailHog dev), plantillas, DI; Api: endpoints + Swagger) · frontend-web/ (campana + feed + badge).
- **Migraciones EF**: `AddNotifications` (tabla `Notifications` + índice `(OrganizationId, RecipientUserId, ReadAt)` + `Status`).
- **Campo Identity**: `User.PreferredLanguage` (default `es`) + PATCH perfil — mínimo toque en Identity (autorizado por D5).
- **Dependencias nuevas**: ninguna (MailKit ya presente o SMTP nativo — verificar; si MailKit falta, declarar en plan §9 con licencia MIT).
