# Plan 009: notification-core

> Spec: `specs/009-notification-core/spec.md` · Tareas: `specs/009-notification-core/tasks.md`
> Decisiones D1–D7 aprobadas (2026-12-22).

## 1. Bounded contexts

| Contexto | Impacto |
|---|---|
| **Notification (nuevo)** | Proyectos `Fixedfy.Domain.Notification` (agregado `Notification` + reglas de estado) y `Fixedfy.Application.Notification` (handlers consumidores de eventos + casos de uso de lectura). |
| Ticketing | Sin cambios de código: sus 5 eventos ya se publican tras commit (solo tests de integración del flujo). |
| Identity | Toque mínimo: `User.PreferredLanguage` (default `es`) + PATCH perfil (D5). |
| Infrastructure | Repositorio `Notification` (EF, filtro global, dual-BD), `IEmailSender`→`SmtpEmailSender` (SMTP configurable, MailHog dev), plantillas `Templates/{es,en}/`, DI. |
| Api | Endpoints feed/unread-count/read + Swagger. |
| frontend-web | Campana + feed + badge (React Query, `api-client` regenerado). |

## 2. Agregados y reglas

- `Notification` (raíz): estado `Pending → Sent | Failed → Dead`; `MarkRead` idempotente; `Attempts` máx 3 con backoff; `LastErrorCode` sin PII.
- Política de destinatarios por evento (D2) en Application.Notification (puerto `INotificationRecipientPolicy` interno si testabilidad lo pide).
- In-app SIEMPRE se crea (entrega local); email best-effort post-commit (fallo no afecta HTTP).

## 3. Contrato API

`GET /api/v1/notifications` (`?page&pageSize&unread`, `X-Total-Count`) · `GET /api/v1/notifications/unread-count` · `POST /api/v1/notifications/{id}/read` (204, idempotente; 404 ajena). Regenerar `api-client` web desde Swagger.

## 4. Migraciones

`AddNotifications`: tabla `Notifications` (tenant + índices `(OrganizationId, RecipientUserId, ReadAt)` y `Status`), nullable `IncidentId`. Test dual-BD. Sin seed de datos de notificación (el seed dev no necesita).

## 5. i18n

Plantillas email es/en + keys web (`notifications.*`) en `es.json`/`en.json`. CI de i18n debe pasar.

## 6. Dependencias (§9)

Verificar si `MailKit` ya está referenciado; si no, declararlo: MailKit (MIT) — alternativa OSS estándar para SMTP con attachments; sin telemetría. Justificación en plan + license-check.

## 7. Tests

Unit: reglas de estado del agregado, política de destinatarios, reintentos→Dead, resolución de idioma/plantilla. Integración: consumo de eventos → notificaciones creadas (in-process MediatR); endpoints con ownership; aislamiento cross-tenant/cross-user; dual-BD. Web: Vitest+RTL para feed/badge.

## 8. Riesgos

- Handler post-commit síncrono puede ralentizar respuestas si SMTP lenta: el envío email va tras `CommitAsync` y el catch aísla fallos; si hace falta, el envío pasa a fire-and-forget con scope propio (decisión del implementador documentada; nunca bloquear la respuesta > 100ms).
- MailHog solo en dev: en test, `IEmailSender` fake/record.
- UoW de 016 disponible en Application.Notification (usar `IUnitOfWork`, no saves de repos — patrón Ticketing).

## 9. Cobertura de verificación

AGENTS §11 + GWT US-1..US-5 + dual + i18n + aislamiento + Swagger + license-check.
