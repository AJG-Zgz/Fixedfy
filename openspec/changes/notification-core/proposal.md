# Propuesta: notification-core (spec 009)

## Why

Los 5 eventos de dominio de Ticketing (`IncidentCreated`, `IncidentStateChanged`, `IncidentAssigned`, `IncidentCommented`, `IncidentAttachmentAdded`) se publican tras commit vía MediatR desde las specs 006–008 y no tienen consumidores: los usuarios no reciben avisos de asignaciones, resoluciones ni comentarios. El roadmap exige el bounded context Notification y AGENTS §7 fija canales, plantillas i18n y reintentos con DLQ.

## What Changes

- **Nuevo bounded context Notification**: `Domain.Notification` (agregado `Notification` con máquina de estados `Pending → Sent | Failed → Dead`, `MarkRead` idempotente) + `Application.Notification` (consumidores de los 5 eventos con política de destinatarios D2, y casos de uso de lectura).
- **Canal in-app persistido** (siempre) + **canal email SMTP** (best-effort post-commit, reintentos con backoff, 3 fallos → Dead/DLQ; fallo aislado de la respuesta HTTP).
- **Migración EF** `AddNotifications` con filtro global de tenant (escrituras ya protegidas por `TenantWriteInterceptor` de 016) + tests dual-BD.
- **API**: `GET /api/v1/notifications` (paginada), `GET /unread-count`, `POST /{id}/read` — ownership estricto del destinatario.
- **Plantillas i18n es/en** según `User.PreferredLanguage` (campo nuevo en Identity, default `es`) — asunto/cuerpo sin PII (sin cuerpo de comentario ni nombres de fichero).
- **Web**: campana + feed + badge de no leídas (React Query + api-client regenerado + i18n ES/EN).

## Impact

- **Affected specs**: nueva capability `notification-core` (sin deltas sobre specs existentes).
- **Affected code**: backend (nuevos proyectos Domain/Application Notification; Infrastructure persistencia+SMTP+plantillas; Api endpoints; Identity toque mínimo `PreferredLanguage`), frontend-web (feed).
- Fuera de alcance: push Expo (spec sucesiva), SLA/escalation, digest, `QuotaExceeded` (con billing).
