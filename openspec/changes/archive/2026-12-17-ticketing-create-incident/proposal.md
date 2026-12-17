# Propuesta: ticketing-create-incident (spec 006)

## Por qué

Segunda spec del contexto Ticketing y **primer valor de negocio del MVP**: sin incidencias no hay producto. El roadmap Fase 2 la define como `Incident` (título, descripción Markdown, categoría, prioridad) con reglas en Domain, evento `IncidentCreated`, hook `IQuotaGuard.AllowCreateTicket` (NoOp con billing off), lista paginada + detalle; web formulario+lista y móvil crear+lista. Depende de 005 (taxonomía, fusionada) y 003 (permisos `Incident:Create`/`Incident:View` ya en catálogo).

## Qué cambia

- **Agregado `Incident`** con estado único `Open` (D5), referencia humana por tenant `INC-NNNNNN` (D1: contador atómico en BD + índice único) y evento `IncidentCreated` (sembrado para 009).
- **Casos de uso** `CreateIncident` (guardas ordenadas: forma → taxonomía activa del tenant → cuota `IQuotaGuard` → contador) / `ListIncidents` (paginación + `X-Total-Count`, board compartido D3) / `GetIncident` (404 uniforme sin oráculo).
- **API**: `POST|GET /api/v1/incidents`, `GET /api/v1/incidents/{id}` — sin permisos nuevos.
- **Web**: formulario + lista paginada + detalle read-only (D7); descripción como texto plano seguro (D2, sin superficie XSS).
- **Móvil**: crear + lista + detalle online (D4); api-client regenerado.
- **Migración aditiva `AddIncidents`** (tablas `Incidents` + `ReferenceCounters`) dual-BD con **test de concurrencia del contador** en Postgres y SQL Server.
- **Deuda de 005 cerrada** (T8): operationIds camel del doc vivo completo + reconciliación de fixtures web/móvil.

## Alcance y fuera de alcance

Actores: members activos con `Incident:Create`/`Incident:View`. Sin PII nueva (emails de creadores solo dentro del tenant, D8). Fuera: transiciones/asignación/comentarios (007), adjuntos (008), notificación (009), filtros/Kanban (011), offline (013), cuotas reales (014), render Markdown rico (011).

## Componentes afectados

`backend/src/Fixedfy.Domain.Ticketing` · `backend/src/Fixedfy.Application.Ticketing` · `backend/src/Fixedfy.Infrastructure/Persistence` (configs, repos, contador, migración) · `backend/src/Fixedfy.Api` (endpoints, textos, swagger) · `frontend-web/src/features/incidents` (nuevo) · `mobile/src/features/ticketing` (nuevo) + api-clients y fixtures · sin cambios en Identity/Billing ni artefactos protegidos.

## Riesgos principales (proporcionados)

- Contador atómico bajo concurrencia → `UPDATE` condicional verificando filas + índice único + reintento máx. 3; **tests de concurrencia dual-BD obligatorios**.
- Acceso cross-tenant → filtro global + repos + 404 uniforme + tests negativos.
- Markdown/XSS → almacenamiento como texto, visualización texto plano (D2), validación de forma, sin `innerHTML`.
- Cuota → `IQuotaGuard` antes de tocar el contador; NoOp con billing off; 403 `QuotaExceeded` con mapeo existente verificado.

Seguridad: ASVS 5.0.0 L2 aplicable (autorización por permiso contra BD, validación de entrada, sin TenantId del cliente, errores sin oráculo). Sin secretos ni criptografía nuevas.

## Compatibilidad y despliegue

Aditivo: recursos/tablas/endpoints nuevos, nada existente modificado (T8 renombra **route names** internos de swagger, sin cambio de rutas HTTP). Reversión: revert del PR. Sin dependencias NuGet/npm nuevas.
