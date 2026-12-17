# Design: ticketing-create-incident (spec 006)

> Espeja `specs/006-ticketing-create-incident/spec.md` y `plan.md`. Riesgo proporcional: primera entidad de negocio del Ticketing con concurrencia (contador) y contenido libre (Markdown); sin secretos ni criptografía.

## 1. Componentes y capas

```
Fixedfy.Domain.Ticketing
  Incident (raíz; Create único comportamiento en 006; estado Open)
  ReferenceCounter como concepto de dominio (Reference.Next(counterValue)); persistencia atómica en Infrastructure
  ValueObjects: IncidentId, Reference, IncidentTitle, IncidentDescription, IncidentStatus, ActorId (Guid opaco)
  Events: IncidentCreated
Fixedfy.Application.Ticketing
  Ports: IIncidentRepository, IReferenceCounter, IUserDirectory (email por userId; nuevo, ISP)
  Commands: CreateIncident  Queries: ListIncidents, GetIncident
Fixedfy.Infrastructure
  Persistence: IncidentConfiguration, ReferenceCounterConfiguration, EfIncidentRepository,
               contador atómico (UPDATE condicional + filas afectadas + reintento),
               projection de enriquecimiento (category/priority-name por join con taxonomía 005,
               created-by-email por join con Users), IUserDirectory
  Migrations: AddIncidents (Incidents + ReferenceCounters)
Fixedfy.Api
  Endpoints: IncidentEndpoints (finos) · Resources/IncidentTexts · swagger kebab + guardián
frontend-web/src/features/incidents (nuevo) · mobile/src/features/ticketing (nuevo)
```

## 2. Contrato y flujos de datos

- Creación: endpoint → policy `Incident:Create` → validador FluentValidation → handler: (1) guarda de forma; (2) taxonomía vía repos de 005 (activa + del tenant; error `InvalidCategory`/`InvalidPriority` uniforme); (3) `IQuotaGuard.AllowCreateTicket` (NoOp con billing off; denegación → `QuotaExceededException` → 403 mapeo existente); (4) contador atómico + insert con reintento (máx. 3) ante carrera del índice único; (5) auditoría `IncidentCreated` + evento de dominio.
- Lecturas: policy `Incident:View` → query handler → repo con filtro global → projection con enriquecimiento por join (nombres de taxonomía vigentes; `created-by-email` de `Users` **del mismo tenant**) → 200 + `X-Total-Count` en lista.
- El `TenantId` SIEMPRE de `ITenantContext`; el `ActorId` lo resuelve Api del claim `sub` (solo auditoría y `created-by`).

## 3. Límites de confianza y aislamiento

- Filtro global EF (convención por `OrganizationId`) + repos con parámetro de tenant + **404 uniforme** (inexistente ≡ cross-tenant) + tests negativos obligatorios.
- `category-id`/`priority-id` ajenos o inactivos → `422` sin oráculo (misma respuesta).
- Permisos: `Incident:Create`/`Incident:View` del catálogo de 003 sin cambios; gates heredados (`PasswordChangeRequired`, `TwoFactorRequired`) intactos.
- PII: `created-by-email` visible **solo dentro del tenant** (join tenant-scoped); jamás en logs ni en payloads de notificación (009).

## 4. Persistencia y esquema

- `Incidents`: OrganizationId NOT NULL (convención), Reference ≤16 con unique `(OrganizationId, Reference)`, Title ≤150, DescriptionMarkdown ≤10.000 (validación por VO), CategoryId/PriorityId Guid NOT NULL **sin FK** (integridad lógica: la taxonomía nunca se borra, D2-005), Status ≤20, CreatedBy Guid, timestamps DateTimeOffset. Índice `(OrganizationId, CreatedAt)` para la lista.
- `ReferenceCounters`: OrganizationId PK, LastNumber, **concurrency token** (patrón `RefreshToken.Version` de 003); el incremento es `UPDATE … SET LastNumber += 1` leyendo el valor resultante y verificando filas afectadas; el índice único es la defensa final y el handler reintenta (nueva lectura del contador, máx. 3).

## 5. Threat modeling proporcional

| Amenaza | Control | Evidencia |
|---|---|---|
| Lectura/escritura cross-tenant | Filtro global + repos + 404 uniforme + tests negativos | Integración dual-BD |
| Carrera del contador → referencias duplicadas | UPDATE atómico + concurrency token + índice único + reintento | **Test de concurrencia dual-BD obligatorio** |
| Abuso de cuota | `IQuotaGuard` antes del contador; NoOp con billing off; 403 `QuotaExceeded` | Test con provider denegante |
| XSS vía descripción Markdown | Almacenar texto, mostrar texto plano (sin `innerHTML`), validación de forma | Test anti-XSS estático web/móvil |
| Validación cruzada falseable | Taxonomía validada en servidor contra repos; ids del cliente solo referencia | Unit + integración |
| Fuga de PII | Email del creador solo en respuestas del tenant; sin PII en logs/diffs | Scan de diffs (patrón 004) |

ASVS 5.0.0 L2: autorización por permiso por petición, validación de todas las entradas, errores uniformes sin oráculo, auditoría de mutaciones. IDs exactos contrastados en auditoría de fase (no se inventan en deltas).

## 6. Decisiones registradas

- D1–D4 aprobadas por el usuario (2026-12-16): referencia `INC-NNNNNN` por tenant; Markdown como texto plano seguro en 006; board compartido; móvil crear+lista+detalle.
- D5–D8 del orquestador (ratificables): estado único `Open`; categoría/prioridad activas del tenant con 422 sin oráculo y nombres por join (sin snapshot); detalle web read-only; `created-by-email` por join tenant-scoped.
- Contador sin reset anual (menos concurrencia y piezas).
- Deuda de presentación registrada: render Markdown rico (011, con license-check).
- Deuda de 005 cerrada en T8: operationIds camel de 002–004 + fixtures web/móvil reconciliados (un solo fixture canónico).

## 7. Riesgos residuales y observabilidad

- Residuales: ninguna decisión crítica abierta; el reintentado del contador está acotado (máx. 3) y probado.
- Observabilidad: auditoría `IncidentCreated`; logs Serilog sin PII; health checks intactos.

## 8. Estrategia de pruebas

Domain unit ≥80% · Application unit (guardas, reintentos, validadores) · Api dual-BD (US-1…US-3, **concurrencia del contador por motor**, cuota, aislamiento, 403) · web Vitest+RTL ≥70% · móvil Jest · seguridad negativa. Referencias: spec §9; tasks T1–T8.
