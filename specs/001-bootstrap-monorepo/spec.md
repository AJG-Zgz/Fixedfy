# Spec 001: Bootstrap del monorepo y plataforma base

> **Estado**: APROBADA
> **Rama**: `feat/specs-001-bootstrap-monorepo` · PR con `Closes specs/001`
> **Referencia**: `docs/roadmap-mvp.md` Fase 0. Spec de plataforma: habilita todas las demás; no contiene funcionalidad de negocio.

## 1. Contexto

- **Bounded context**: — (plataforma/habilitación). Sienta la estructura para los seis contextos: `Ticketing, Identity & Tenancy, Notification, File, Reporting, Billing`.
- **Problema / motivación**: no existe código aún. Sin esqueleto, CI y convenciones ejecutables, ninguna spec posterior puede implementarse ni verificarse (dual-BD, license-check, i18n y OpenAPI son puertas de CI desde el primer PR).
- **Fuera de alcance**: toda funcionalidad de negocio (auth 002, tenants 003, ticketing 005+), entidades de dominio reales, migraciones con tablas (ver decisión aprobada P1), Stripe/SSO.

## 2. Actores y permisos

| Actor | Permiso requerido (política) | Notas |
|---|---|---|
| Sin autenticar | — | Solo `GET /health/live`, `GET /health/ready` y `GET /` (README §2). Swagger solo en entornos dev por configuración. |
| Dev / CI | — | Ejecutan compose, migraciones y pipeline; no es actor de API. |
| `TenantAdmin` (seed dev) | Se crea en seed, sin endpoints propios aún | `admin@fixedfy.test` / `Admin123!` en tenant `test-tenant`; solo para arranque local, jamás en prod. |

> La matriz completa de políticas (`Incident:*`, `Tenant:*`, `User:*`) llega en 003; aquí se deja el mecanismo de autorización por políticas cableado y un policy-handler de ejemplo.

## 3. Historias de usuario (Given/When/Then)

### US-1: Arranque local con un comando

- **Given** un desarrollador con Docker, .NET 8 SDK y Node 20+ en un clone limpio
- **When** ejecuta `docker compose -f deploy/docker-compose.yml up --build` y luego el quickstart del README (API, web, móvil)
- **Then** la API responde en `https://localhost:7001/swagger`, la web sirve el shell i18n en ES/EN y `npx expo start` arranca sin errores de configuración.

### US-2: Health checks reales

- **Given** la API arrancada con Postgres y storage Local configurados
- **When** se consulta `GET /health/ready`
- **Then** responde `200` con estado y checks de BD y storage; y **Given** la BD caída, **When** se consulta, **Then** responde `503` marcando el check degradado (sin stack traces ni detalles internos).

### US-3: CI como puerta de calidad desde el primer merge

- **Given** un PR contra `main`
- **When** se ejecuta el pipeline
- **Then** corre en orden: `dotnet format --verify` → build con warnings-as-errors → unit tests → integración **dual-BD (Postgres + SQL Server vía Testcontainers)** → tests web → tests móvil → `license-check` (OSS) → Sonar → docker build; y falla el PR si falta una traducción ES/EN de alguna key registrada.

### US-4: EF Core agnóstico de motor

- **Given** la cadena de conexión y `Database__Provider` por env (`Postgres | SqlServer | Sqlite`)
- **When** se cambia el proveedor sin tocar código
- **Then** el contexto aplica las mismas configuraciones (`IEntityTypeConfiguration`) y el design-time factory genera migraciones utilizables en ambos motores; ningún `FOR SYSTEM_TIME`, `ILIKE`, `TOP` ni hint aparece en `Domain/Application`.

### US-5: Observabilidad y cuotas por defecto seguras

- **Given** cualquier petición procesada
- **When** se inspeccionan los logs
- **Then** son JSON Serilog con `traceId`, `tenantId`, `userId` y **sin PII** (nunca emails, cuerpos de ticket ni tokens).
- **Given** `Billing:Enabled=false`
- **When** cualquier código pide `IQuotaGuard.AllowCreateTicket(tenant)` o `AllowAddAttachment(tenant, bytes)`
- **Then** el `NoOpQuotaGuard` registrado permite siempre; con `Enabled=true` y `Provider=Mock`, el `MockBillingProvider` responde según límites configurables en dev.

### US-6: Contratos y convenciones vivos

- **Given** la API arrancada
- **When** se descarga `/swagger/v1/swagger.json`
- **Then** existe, versiona `/api/v1`, usa kebab-case en JSON y toda respuesta de error futura sigue RFC7807 (el middleware de `ProblemDetails` y el de correlación/trace ya están registrados y cubiertos por test).

## 4. Contrato API

### `GET /health/live`

- **Request**: sin cuerpo ni auth.
- **Response (200)**:

```json
{ "status": "healthy" }
```

- **Errores**: ninguno por diseño (liveness no toca dependencias).

### `GET /health/ready`

- **Request**: sin cuerpo ni auth.
- **Response (200)**:

```json
{
  "status": "healthy",
  "checks": {
    "database": "healthy",
    "storage": "healthy"
  }
}
```

- **Response (503)**: mismo cuerpo con `"status": "degraded"` y el check fallido marcado; `Content-Type: application/health+json`.
- **Errores**: `503` es el único código previsto (no aplica ProblemDetails en health por convención de probes).

### `GET /`

- **Request**: sin auth.
- **Response (200)**:

```json
{
  "service-name": "fixedfy-api",
  "api-version": "v1",
  "docs-url": "/swagger",
  "health-url": "/health/ready"
}
```

- **Paginación**: N/A en esta spec (no hay colecciones). Cuando existan: `?page&pageSize` + `X-Total-Count`.
- **Códigos ProblemDetails (convención que queda registrada y testeada para todas las specs futuras)**: `400` validación (FluentValidation), `401` sin/expirado token, `403` incluido `QuotaExceeded` como `application/problem+json` con `code`, `404`, `409` conflicto de estado, `422` regla de dominio.

## 5. Reglas de dominio y cuotas de billing

- **Reglas de dominio**: ninguna de negocio en esta spec. Quedan en Domain los cimientos que todas usarán: `Result` operativo para casos de uso, `IDateTimeProvider` (`DateTimeOffset.UtcNow`), Value Objects base de ejemplo documentado (`StorageKey` se materializa en 008) y el patrón de eventos de dominio (publicación in-process vía MediatR).
- **Validación CQRS**: `ValidationBehavior` global en el pipeline de MediatR (Application) ejecuta todos los `IValidator<TRequest>` de FluentValidation antes del handler, tanto en **Commands como en Queries**. Validación fallida → corto-circuito sin ejecutar el handler → `400` RFC7807 con los errores. Nunca se valida dentro de controllers ni handlers.
- **Cuotas vía `IQuotaGuard`**: puertos `AllowCreateTicket(tenant)` / `AllowAddAttachment(tenant, bytes)` definidos en Application; implementaciones `NoOpQuotaGuard` (default, `Billing:Enabled=false`) y `MockBillingProvider`-backed para dev. Registro por configuración (OCP: nuevo proveedor = nueva clase).
- **Eventos de dominio emitidos**: ninguno aún; infraestructura de publicación lista. `QuotaExceeded` se emitirá en 014.
- **Ticketing jamás referencia a Billing**: el scaffold ya coloca `IQuotaGuard` en Application y las implementaciones en Infrastructure para que sea imposible invertirlo.

## 6. Multi-tenancy, seguridad y auditoría

- **Filtro por tenant**: `ITenantContext` (claim `tenant_id` + `X-Tenant-Slug`) y mecanismo de global query filter por `OrganizationId` registrados y documentados; sin entidades tenant aún, se entrega con un test de contrato que verifica que cualquier `EntityType` con `OrganizationId` queda filtrado (se completará en 003 con datos reales).
- **Auditoría**: el pipeline MediatR reserva el punto de extensión (behavior) donde 003 enchufará el interceptor/behavior de `AuditLog`; en esta spec no hay mutaciones que auditar.
- **PII / RGPD**: Serilog con enriquecedores `traceId/tenantId/userId` y sin PII (test que afirma ausencia de emails/tokens en sinks de memoria); secretos solo por env (`Jwt__*`, `ConnectionStrings__*`, `Smtp__*`); TLS con certificado dev en compose; nada de datos personales en seed más allá del admin dev documentado.

## 7. i18n keys (ES/EN obligatorios)

| Key | ES | EN |
|---|---|---|
| `app.title` | Fixedfy | Fixedfy |
| `common.error.generic` | Algo salió inesperado. Inténtalo de nuevo. | Something went wrong. Please try again. |
| `common.retry` | Reintentar | Retry |
| `common.loading` | Cargando… | Loading… |
| `health.status.healthy` | Operativo | Operational |
| `health.status.degraded` | Servicio degradado | Degraded service |

> Backend: `.resx` ES/EN para los mensajes de ProblemDetails genéricos. Web/móvil: `es.json`/`en.json` con estas keys y el provider i18next configurado (ES por defecto). El check de CI de §US-3 usa este set como primera prueba.

## 8. Tests de aceptación

- [ ] US-2: integración `HealthReady_DbAndStorageUp_Returns200WithChecks` y `HealthReady_DatabaseDown_Returns503Degraded`, en Postgres **y** SQL Server (Testcontainers).
- [ ] US-4: integración `EfProvider_SwitchPostgresSqlServer_SameModelApplies` (mismas tablas/config al migrar ambos motores) + test estático/analizador que falla si aparece SQL específico de motor en `Domain/Application`.
- [ ] US-5: unit `NoOpQuotaGuard_AnyTenant_AlwaysAllows`; unit `SerilogSink_RequestWithPii_LogsWithoutPii`.
- [ ] US-5 (validación CQRS): unit `ValidationBehavior_CommandWithValidationErrors_HandlerNeverRuns` e igual para Queries; integración `ProblemDetails_ValidationBehaviorFailure_Returns400Rfc7807`.
- [ ] US-6: integración `ProblemDetails_ValidationFailure_Returns400Rfc7807` (endpoint de prueba interno eliminado tras el test o marcado `[ApiExplorerSettings(IgnoreApi=true)]`) y `SwaggerJson_Exists_AndVersionsV1`.
- [ ] US-1/US-3: script/e2e de smoke en CI que levanta compose y golpea `/health/ready`; job de license-check y de i18n (key presente en ES y EN) en verde.
- [ ] Cobertura: ≥80% en lo que exista de Domain/Application (cimientos) y scaffolds medibles.

## 9. Notas para `plan.md`

- **Áreas afectadas**: backend/ (solución de 4 proyectos + tests), frontend-web/ (Vite+React+TS shell: router, providers React Query/Zustand/i18next, error boundary), mobile/ (Expo Router skeleton + sesión vacía), deploy/ (compose: api + postgres + mailhog; Dockerfile.api), `.github/workflows/ci.yml`, docs/ (este scaffold no modifica README salvo que falte algo).
- **Migraciones EF previstas**: ninguna con tablas (ver decisión aprobada P1); se entrega design-time factory + convenciones (`OrganizationId` index/filter por convención, `decimal(18,4)` para dinero, `DateTimeOffset` por defecto).
- **Dependencias nuevas** (nombre, versión, licencia SPDX, por qué no hay alternativa OSS):

| Dependencia | Versión | Licencia SPDX | Por qué |
|---|---|---|---|
| Microsoft.EntityFrameworkCore (+.SqlServer, .Npgsql, .Design) | 8.x | MIT | Requisito README §5; agnosticismo exigido |
| MediatR | 12.x | Apache-2.0 | Eventos in-process y pipeline (README §4) |
| FluentValidation (+.DependencyInjection) | 11.x | Apache-2.0 | Validación obligatoria AGENTS.md §3 |
| Serilog (+AspNetCore, +Sinks.Console JSON) | 3.x/4.x | Apache-2.0 | Logs JSON sin PII (AGENTS.md §10) |
| Swashbuckle.AspNetCore | 6.x | MIT | OpenAPI/Swagger (README §5) |
| xUnit + FluentAssertions + Testcontainers | 2.x / 7.x / 3.x | Apache-2.0 / Apache-2.0 | Tests y dual-BD (AGENTS.md §4); FluentAssertions v8+ cambia licencia → fijar 7.x |
| React, Vite, React Query, Zustand, i18next, zod, react-hook-form | 18/5/5/5/23/3/7 | MIT | Stack fijado README §5 |
| Vitest + @testing-library/react | 2.x / 16.x | MIT | Tests web ≥70% |
| Expo SDK + expo-router + expo-secure-store | 52.x | MIT | Stack móvil fijado |

> Todas OSI-permitidas. El `plan.md` congelará versiones exactas y pasará `dotnet-project-licenses` + `npm license-checker`.

## Decisiones aprobadas

- **P1 — Migración inicial**: no crear migraciones/tablas de negocio en 001; entregar design-time factory y convenciones. Las primeras migraciones reales se incorporan junto con las entidades de sus specs.
- **P2 — Seed de desarrollo**: solo `test-tenant` y `admin@fixedfy.test`; no incluir categorías ni incidencias de demo.
- **P3 — Git y PR**: 001 incluye inicialización/configuración del repositorio, rama `main`, protección/configuración de CI y plantilla de PR. La protección remota de `main` requiere permisos del proveedor Git y se documentará como paso operativo si no puede automatizarse.
- **P4 — Shell web**: layout básico con selector de idioma ES/EN visible, además de providers y error boundary.
- **P5 — Bases de datos local/CI**: Compose local incluye Postgres + Mailhog; SQL Server se cubre con Testcontainers en CI.
- **P6 — Herramientas de desarrollo (decisión 2026-11-28)**: Docker Desktop se acepta como *herramienta local* del desarrollador; la política OSS de `AGENTS.md` §9 aplica a dependencias del producto (NuGet/npm), no al tooling. Alternativa compatible: Podman Desktop (Apache-2.0). El job `license-check` de CI no cambia.

---

**Resumen**: spec de plataforma que entrega monorepo ejecutable (backend Clean/DDD, web, móvil), compose dev, CI con dual-BD + license-check + i18n, health checks reales, ProblemDetails/trace como convención viva, `IQuotaGuard` NoOp por defecto y cimientos de tenant/observabilidad. Sin funcionalidad de negocio.

**Aprobación**: el usuario aprobó esta spec y las decisiones P1–P6. No se autoriza funcionalidad fuera del alcance acordado. La implementación sigue bloqueada hasta revisar el plan y crear/aprobar `tasks.md`.
