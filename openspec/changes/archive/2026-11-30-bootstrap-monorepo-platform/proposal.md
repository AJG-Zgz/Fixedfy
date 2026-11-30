# Proposal: Bootstrap del monorepo y plataforma base

## Why

No existe código aún en el repositorio: solo gobernanza (`AGENTS.md`, `specs/001`, `.opencode/`, baseline OWASP). Sin esqueleto ejecutable (monorepo, solución .NET con capas, frontends, compose y CI), ninguna spec funcional posterior (002 auth, 003 tenancy, 005 ticketing…) puede implementarse ni verificarse, porque dual-BD, license-check, i18n ES/EN y OpenAPI son puertas de CI desde el primer PR.

Esta change es el espejo OpenSpec de **`specs/001-bootstrap-monorepo/`** (spec APROBADA con decisiones P1–P6): la fuente de verdad funcional sigue siendo esa carpeta; aquí se capturan los requisitos observables de plataforma que las demás specs heredarán.

## What Changes

- Crear el monorepo ejecutable: `backend/` (solución .NET 8 con `Domain → Application → Infrastructure → Api`), `frontend-web/` (React 18 + TS + Vite), `mobile/` (Expo Router), `deploy/` (compose: API + Postgres + Mailhog) y `.github/workflows/ci.yml`.
- Nuevos endpoints operativos públicos: `GET /`, `GET /health/live`, `GET /health/ready` (checks de BD y `IFileStorage`, `application/health+json`, sin detalles internos).
- Convenciones API vivas y testeables: versionado `/api/v1`, JSON kebab-case, `ProblemDetails` RFC7807, middleware de correlación/trace, Swagger solo en Development.
- Cimientos de dominio/plataforma: `Result` operativo, `IDateTimeProvider` UTC, `IQuotaGuard` con `NoOpQuotaGuard` (default) y Mock para dev, pipeline MediatR con `ValidationBehavior` global (FluentValidation en Commands y Queries).
- Cimientos multi-tenant: `ITenantContext` (claim `tenant_id` + `X-Tenant-Slug`) y convención de filtro global por `OrganizationId`, verificados con test de contrato (sin entidades reales hasta spec 003, decisión P1).
- EF Core agnóstico: selector `Database__Provider` (Postgres | SqlServer | Sqlite-dev-only), design-time factory, **sin tablas ni migraciones de negocio** (P1).
- Observabilidad: Serilog JSON con `traceId/tenantId/userId` y garantía testeada de no-PRI.
- CI: format → build (warnings-as-errors) → unit → integración dual-BD (Postgres + SQL Server vía Testcontainers; local solo Postgres, P5) → tests web/móvil → license-check OSS → i18n ES/EN → docker build.
- Sin BREAKING: no existe superficie previa. Fuera de alcance: auth 002, tenancy 003, ticketing 005+, entidades/migraciones reales, Stripe/SSO.

## Capabilities

### New Capabilities

- `api-foundation`: superficie HTTP operativa y contratos — `GET /`, health live/ready con degradado 503, versionado `/api/v1`, ProblemDetails RFC7807 (400/401/403/404/409/422), paginación convención, OpenAPI/Swagger restringido a Development.
- `multi-tenant-foundation`: derivación del contexto tenant desde identidad confiable y convención de filtrado por `OrganizationId` aplicable a toda entidad que lo declare (mecanamiento + test de contrato; aislamiento con datos reales llega en 003).
- `data-platform`: persistencia agnóstica de motor — mismo modelo EF sobre PostgreSQL/SQL Server según configuración, design-time factory, sin SQL de motor en Domain/Application, seed solo Development.
- `quota-guard`: puerto `IQuotaGuard` (`AllowCreateTicket`, `AllowAddAttachment`) con comportamiento por configuración: `NoOpQuotaGuard` permite siempre con `Billing:Enabled=false`; Mock aplicable en dev; Ticketing nunca referencia Billing.
- `observability`: logs estructurados JSON Serilog con `traceId`, `tenantId`, `userId`; prohibición verificada de PII/tokens/cuerpos HTTP; correlación request-response.

### Modified Capabilities

(none — `openspec/specs/` está vacío)

## Impact

- **Código**: repositorios nuevos `backend/`, `frontend-web/`, `mobile/`, `deploy/`, `.github/workflows/ci.yml`.
- **Dependencias**: las declaradas en `plan.md` §9 (EF Core 8.x, MediatR 12.x, FluentValidation + DI extensions, Serilog, Swashbuckle, xUnit/FluentAssertions 7.x/Testcontainers, React/Query/Zustand/i18next/zod/RHF, openapi-typescript/fetch, Vitest/RTL, Expo SDK); SPDX verificado al congelar lockfiles (P6: Docker Desktop como tooling, licencia fuera del license-check de producto).
- **Contratos**: swagger.json → api-client generado para web y móvil; el pipeline valida sincronía.
- **Seguridad**: baseline OWASP aplicable desde el primer endpoint (health sin fuga de detalles, CORS allowlist dev, HTTPS dev, Swagger no productivo). Riesgos principales: exposición de readiness/health, seed dev con credenciales documentadas (prohibido en prod), drift api-client.
- **Docs**: `README.md` quickstart funcional; `THIRD-PARTY-NOTICES.md` cuando aplique; `docs/` sin cambios salvo referencias.
- **Reversión**: verde git (aún no inicializado, P3 incluido en tasks) — la reversión es borrar los directorios creados; no hay datos ni despliegues involucrados.
