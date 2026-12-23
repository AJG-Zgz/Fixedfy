# Delta de especificación: notification-core

## Purpose

Consumir los eventos de dominio de Ticketing para generar notificaciones in-app persistidas y emails con plantillas i18n, con política de destinatarios, reintentos con DLQ, ownership estricto y aislamiento multi-tenant — sin cambios en Ticketing.

## ADDED Requirements

### Requirement: Notificación in-app por evento de Ticketing

El sistema SHALL consumir los eventos `IncidentCreated`, `IncidentStateChanged`, `IncidentAssigned`, `IncidentCommented` y `IncidentAttachmentAdded` publicados tras commit y SHALL crear notificaciones in-app persistidas según la política de destinatarios (asignado para Assigned/Created/AttachmentAdded; creador y asignado para StateChanged a Resolved/Rejected y Commented), excluyendo siempre al actor causal y sin incluir contenido sensible (cuerpo de comentario, nombre de fichero).

#### Scenario: Asignación notifica al asignado
- **GIVEN** un incidente asignado (manual o round-robin) a un agente
- **WHEN** `IncidentAssigned` se publica tras commit
- **THEN** se crea 1 notificación in-app para el asignado, excluido el actor, y su unread-count incrementa

#### Scenario: Comentario notifica sin cuerpo
- **GIVEN** un comentario nuevo de un autor
- **WHEN** `IncidentCommented` se publica
- **THEN** se crean notificaciones in-app para creador y asignado (excluido el autor), sin el cuerpo del comentario

### Requirement: Entrega email con reintentos y DLQ

El sistema SHALL enviar email para las notificaciones del canal Email (asignación) usando `IEmailSender` con la plantilla en el idioma `PreferredLanguage` del destinatario (default `es`), con hasta 3 intentos con backoff; al agotarlos SHALL marcar la notificación `Dead` (DLQ consultable), sin registrar el email del destinatario en logs y sin afectar la respuesta HTTP del caso de uso origen.

#### Scenario: Email entregado en idioma del destinatario
- **GIVEN** un asignado con `PreferredLanguage` = en
- **WHEN** se procesa la notificación de asignación
- **THEN** se envía la plantilla EN y la notificación queda `Sent`

#### Scenario: Agotamiento de reintentos
- **GIVEN** un `IEmailSender` que falla siempre
- **WHEN** se agotan los 3 intentos con backoff
- **THEN** la notificación queda `Dead` con `LastErrorCode` sin PII y la respuesta HTTP original fue intacta

### Requirement: Feed con ownership y aislamiento multi-tenant

El sistema SHALL exponer `GET /api/v1/notifications` (paginada `page`/`pageSize` + `X-Total-Count`, filtro `unread`), `GET /api/v1/notifications/unread-count` y `POST /api/v1/notifications/{id}/read` (204 idempotente), accesibles solo para el destinatario (`RecipientUserId == userId` del JWT) y filtradas por `OrganizationId`; el sistema SHALL aplicar el filtro global EF y la protección del interceptor de escritura de tenant.

#### Scenario: Lectura de feed propia
- **GIVEN** un usuario con notificaciones, algunas leídas
- **WHEN** consulta `?unread=true` y marca una como leída
- **THEN** recibe solo las no leídas propias con `X-Total-Count`, y el unread-count baja

#### Scenario: Aislamiento cross-tenant y cross-user
- **GIVEN** notificaciones de tenant A y B y de usuarios distintos
- **WHEN** un usuario de A consulta su feed o intenta marcar una notificación de B/ajena
- **THEN** no ve ninguna de B y la ajena responde `404`

### Requirement: Persistencia con estado de notificación

El agregado `Notification` SHALL persistir con migración EF dual (PostgreSQL + SQL Server), filtro global de tenant, índices por `(OrganizationId, RecipientUserId, ReadAt)` y `Status`, con transiciones de estado regidas en Domain (`MarkSent`, `MarkFailed`, `MarkDead`, `MarkRead` idempotente) y persistencia vía `IUnitOfWork` (patrón 016).

#### Scenario: Ciclo de estado completo
- **GIVEN** una notificación in-app creada `Pending`
- **WHEN** se marca leída dos veces
- **THEN** la segunda es no-op (idempotente) y el estado queda consistente
