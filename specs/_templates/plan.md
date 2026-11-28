# Plan — Spec {NNN}: {título}

> Deriva de `spec.md` con estado **APROBADA**. Cambio breaking de API → `/v2` + deprecación.

## 1. Bounded contexts y capas tocadas

| Contexto | Domain | Application | Infrastructure | Api | Web | Mobile |
|---|---|---|---|---|---|---|
| | | | | | | |

## 2. Agregados y entidades

- **Raíz de agregado** (una por transacción):
- **Entidades hijas** (solo accesibles vía raíz):
- **Value Objects inmutables** (p. ej. `TicketId`, `IncidentStatus`, `StorageKey`):
- **Invariantes / reglas** (viven en Domain, no en handlers ni UI):

## 3. Eventos de dominio y flujo entre contextos

| Evento | Lo emite | Lo consume | Acción del consumidor |
|---|---|---|---|
| (p. ej. `QuotaExceeded`) | Ticketing | Notification | Notificar a Admin |

> Ticketing jamás referencia a Billing. Comunicación solo vía `IQuotaGuard` + eventos.

## 4. Contrato API (detalle de implementación)

Por endpoint: comando/query MediatR, DTOs, validación FluentValidation, política de autorización (`[Authorize(Policy="...")]`), mapeo a ProblemDetails (400/401/403/404/409/422) y ejemplo Swashbuckle:

## 5. Datos y migraciones

- **Migración EF** por cambio de modelo, **agnóstica**: nada de `FOR SYSTEM_TIME`, `ILIKE`, `TOP` ni hints de motor.
- `IEntityTypeConfiguration` por entidad; índices; **global query filter** por `OrganizationId`.
- Fechas: `DateTimeOffset.UtcNow` vía `IDateTimeProvider`. Dinero: `decimal + Currency VO`.
- Seed solo dev (`test-tenant`). Nada de `EnsureCreated` en prod.

## 6. Frontend web y móvil

- **Web**: componentes/hooks/api en `features/<context>/`; regenerar api-client desde `/swagger/v1/swagger.json`; keys de React Query (`['<recurso>', tenant, filters]`); stores Zustand; esquemas zod espejo de FluentValidation.
- **Móvil**: rutas Expo Router (`app/(tabs)/...`); offline-first (cache TanStack Query + SQLite, cola outbox con sync al reconectar); push sin PII sensible.

## 7. i18n

- Backend: `.resx` / `IStringLocalizer` ES+EN.
- Web/móvil: `es.json` + `en.json` — todas las keys de la sección 7 de la spec. CI falla si falta alguna.

## 8. Auditoría y seguridad

- Mutaciones registradas en `AuditLog` (interceptor EF / pipeline MediatR):
- PII que NO se loguea ni se envía en push; secretos solo env/KeyVault:
- RGPD (export/delete/retención) si aplica:

## 9. Dependencias nuevas

| Dependencia | Versión | Licencia SPDX | Por qué (y alternativa OSS evaluada) |
|---|---|---|---|

> Solo OSI: MIT, Apache-2.0, BSD-2/3, ISC, LGPL-2.1/3.0 (librería sin modificar), EPL, MPL. Prohibidas: propietarias, UNLICENSED, trial, AGPL vinculado en backend. Deben pasar `license-check` y atribuirse en `THIRD-PARTY-NOTICES.md` si la licencia lo exige.

## 10. Estrategia de tests

- **Unit** (reglas de Domain):
- **Integración dual-BD** con Testcontainers (PostgreSQL + SQL Server):
- **Aislamiento tenant** (A no ve B):
- **Web**: Vitest + RTL ≥70% · **Móvil**: Jest (+ Detox/Maestro en flujos críticos):
- Nombres `Method_Scenario_Expected`.
