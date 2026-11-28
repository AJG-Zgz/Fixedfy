# Spec {NNN}: {título corto}

> **Estado**: BORRADOR | APROBADA | IMPLEMENTADA | VERIFICADA
> **Rama**: `feat/specs-{NNN}-{kebab-feature}` · PR con `Closes specs/{NNN}`

## 1. Contexto

- **Bounded context**: Ticketing | Identity & Tenancy | Notification | File | Reporting | Billing
- **Problema / motivación**:
- **Fuera de alcance**:

## 2. Actores y permisos

| Actor | Permiso requerido (política) | Notas |
|---|---|---|
| (p. ej. Agente) | `Incident:Assign` | Autorización por política, nunca solo rol string |

## 3. Historias de usuario (Given/When/Then)

### US-1: {título}

- **Given** {estado inicial}
- **When** {acción}
- **Then** {resultado observable}

> Un bloque por criterio de aceptación. Cada GWT define un test de aceptación obligatorio (sección 8).

## 4. Contrato API

### `{METHOD} /api/v1/{recurso-kebab-case}`

- **Request**:

```json
{}
```

- **Response (200/201 + Location)**:

```json
{}
```

- **Errores**: `400` validación · `401/403` (incl. `QuotaExceeded` como `application/problem+json`) · `404` · `409` conflicto de estado · `422` regla de dominio (RFC7807 ProblemDetails)
- **Paginación** (si es colección): `?page&pageSize` + cabecera `X-Total-Count`

## 5. Reglas de dominio y cuotas de billing

- **Reglas de dominio** (viven en Domain, dentro de la raíz del agregado):
- **Cuotas vía `IQuotaGuard`** (p. ej. `AllowCreateTicket`, `AllowAddAttachment`) y límites de `Plan` afectados (`maxUsers`, `maxTicketsPerMonth`, `maxStorageBytes`, `slaPremium`):
- **Eventos de dominio emitidos** (p. ej. `IncidentCreated`, `QuotaExceeded`):

> Ticketing jamás referencia a Billing: solo `IQuotaGuard` + eventos. Un agregado por transacción.

## 6. Multi-tenancy, seguridad y auditoría

- **Filtro por tenant** (`OrganizationId` + `ITenantContext`):
- **Auditoría** (`AuditLog{tenant, actor, action, entity, diff, at}`) — mutaciones a registrar:
- **PII / RGPD**: datos sensibles implicados, qué NO se loguea, retención:

## 7. i18n keys (ES/EN obligatorios)

| Key | ES | EN |
|---|---|---|
| | | |

## 8. Tests de aceptación

- [ ] Un test por cada criterio Given/When/Then (naming `Method_Scenario_Expected`)
- [ ] Test de aislamiento multi-tenant (tenant A no ve datos de B)
- [ ] Tests dual-BD (PostgreSQL + SQL Server) si toca EF
- [ ] Cobertura ≥80% Domain/Application (web ≥70%, móvil lógica crítica)

## 9. Notas para `plan.md`

- **Áreas afectadas**: backend/ · frontend-web/ · mobile/
- **Migraciones EF previstas**:
- **Dependencias nuevas** (nombre, versión, licencia SPDX, por qué no hay alternativa OSS):
