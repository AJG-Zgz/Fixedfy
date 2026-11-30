# Tasks

Owners por área: `backend-implementer` (BE), `database-implementer` (DB), `web-implementer` (WEB), `mobile-implementer` (MOB). Orquestador: `development-orchestrator`. Orden TDD dentro de cada grupo: test → código.

## 1. Repositorio y esqueleto del monorepo

- [x] 1.1 (PRIMARIO) `git init`, `.gitignore` multi-stack, rama `main`, primer commit del andamiaje de gobernanza y tag base; verificar con `git status` limpio y `git log` (P3). *El orquestador no puede: su shell solo permite `openspec *`.* ✅ commit `2d9ee60`, tag `base-governance`, `.gitattributes` añadido en `a0732b9`.
- [x] 1.2 (PRIMARIO) Crear estructura de carpetas `backend/ frontend-web/ mobile/ deploy/ docs/` con READMEs de área; verificar que las rutas coinciden con README §6. ✅ commit `a0732b9` (READMEs de backend/frontend-web/mobile/deploy; docs/ preexistente).
- [x] 1.3 (BE) Solución .NET 8: `Fixedfy.sln` + proyectos Domain/Application/Infrastructure/Api + `tests/` por capa, nullable + implicit usings + warnings-as-errors; verificar `dotnet build` en verde. ✅ Ejecutada como primario bajo modo híbrido (andamiaje mecánico); build 0 warnings, 4/4 tests plantilla correctos. NU1903 mitigado fijando System.Net.Http 4.3.4 / System.Text.RegularExpressions 4.3.1 en tests.
- [x] 1.4 (ORQ) `LICENSE` Apache-2.0, `SECURITY.md` y `THIRD-PARTY-NOTICES.md` iniciales; verificar presencia y enlace desde README §14. ✅ Apache-2.0 oficial (11 358 B) + política de reportes + notices iniciales.

## 2. API foundation (spec: api-foundation)

- [x] 2.1 (BE) Tests primero: `HealthReady_DatabaseDown_Returns503Degraded` y `HealthReady_DbAndStorageUp_Returns200WithChecks` (Postgres/Testcontainers) — rojos hasta 2.3. ✅ `HealthEndpointTests` + `HealthReadyWithDatabaseTests` (docker: [Trait "Requires","docker"], skip explícito sin env; CI lo habilita 9.1 con service container). Degraded en verde.
- [x] 2.2 (BE) Test de contrato `RootEndpoint_Get_ReturnsServiceInfo` kebab-case — rojo hasta 2.3. ✅ + `KebabCase_ServiceInfo_KeysAreKebabCase` verdes.
- [x] 2.3 (BE) Implementar `GET /`, `/health/live`, `/health/ready` (checks BD + `IFileStorage`, timeout, `application/health+json` sin detalles); verificar tests 2.1–2.2 en verde. ✅ writer de contrato fija 200/503 (net8 no tiene StatusCodes/ContentType en HealthCheckOptions), timeout 5 s; config de BD/storage diferida a resolución (fix del orquestador para hosts de prueba).
- [x] 2.4 (BE) Tests de middleware: `ProblemDetails_ValidationFailure_Returns400Rfc7807` en host de prueba (sin endpoint artificial en producto) y correlación `X-Trace-Id`; verificar rojos. ✅ `ProblemDetailsMiddlewareTests` (500 sin fuga + `ProblemDetails_ConventionalStatusCodes_ReturnRfc7807` 6 casos + traceId en extension) y `TraceCorrelationTests` (4). ⚠️ seam `/__test-only` en Program.cs gated `Testing:FaultEndpoint=true`+`!Production`+`ExcludeFromDescription` (el factory no puede inyectar middleware antes de UseExceptionHandler — refutado empíricamente; documentado en TestFaultPaths.cs).
- [x] 2.5 (BE) Middleware ProblemDetails RFC7807 + correlación/trace + versionado `/api/v1` + JSON kebab-case; verificar 2.4 en verde. ✅ net8: `AddProblemDetails`+`UseExceptionHandler`+`UseStatusCodePages` (UseProblemDetails es .NET 9). Api.Tests 25/25.
- [x] 2.6 (BE) Swagger/Swashbuckle solo Development + `SwaggerJson_Exists_AndVersionsV1`; verificar test en verde y UI 404 simulando Production. ✅ `SwaggerTests` 3/3. Nota: MapHealthChecks no puebla OpenAPI (paths=["/"] verificado); rutas /api/v1 con sus specs (decisión §3).
- [x] 2.7 (BE) `.resx` ES/EN para mensajes genéricos de ProblemDetails (spec 001 §7) + test de localización por Accept-Language + fallback sin detalles. ✅ Verificado por orquestador: `ProblemDetailsMessages.resx` (neutral EN) + `.es-ES.resx` (7 códigos × title/detail), `LocalizationSetup` (solo Accept-Language, defecto es-ES, antes del pipeline de errores), `ProblemDetailsSetup` limpia 5xx ANTES de traducir. `ProblemDetailsLocalizationTests` 34/34 + `ProblemDetailsResourceParityTests` 3/3 (puerta §8). Satélite `es-ES/Fixedfy.Api.resources.dll` generado. Desviación aceptada: `DefaultRequestCulture=es-ES` ⇒ sin cabecera sirve ES (el test se partió en `...En_...` y `...MissingOrUnsupported_ReturnsDefaultSpanish...`).

## 3. Cimientos de datos y tenant (spec: data-platform, multi-tenant-foundation)

- [x] 3.1 (BE) Tests: `DateTimeProvider_Default_ReturnsUtcNow` con reloj falso; analizador/arquitectura `DomainApplication_NoEngineSql_NoDbContext` (falla con `ILIKE`/`TOP` de muestra); verificar rojos. ✅ Rojo confirmado (CS0246/CS0234) + detección refutada con sonda `TempViolationProbe` (1 failed con ILIKE/TOP, 9/9 al borrarla). `DateTimeProvider_Default_ReturnsUtcNow` vive en Infrastructure.Tests (el proveedor real es tipo de Infrastructure; Application.Tests no referencia capas externas — desviación justificada, contrato intacto). Guard anti-verde-vacuo verificado: `sources.Count > 0` con mensaje explícito.
- [x] 3.2 (BE) `IDateTimeProvider` en Domain/Application + `SystemDateTimeProvider` en Infrastructure; convención `DateTimeOffset` UTC; verificar 3.1 en verde. ✅ `Application/Ports/IDateTimeProvider` (`DateTimeOffset UtcNow { get; }`), `Infrastructure/Clock/SystemDateTimeProvider` + `AddFixedfyClock()` singleton dentro de `AddFixedfyInfrastructure`; composición DI verificada por `DateTimeProviderCompositionTests`. Build 0 warnings; suite 79/79 (base 31 → +48) con `--filter "Requires!=docker"`; format OK. Domain sin dependencias (intacta).
- [x] 3.3 (DB) Tests de convención EF: `TenantFilter_Convention_EntityWithOrganizationId_IsFiltered` (entidad sintética + `ITenantContext` de prueba) y `EfProvider_SwitchPostgresSqlServer_SameModelApplies`; verificar rojos. ✅ Rojo por compilación (CS0246/CS0509/CS0115). Verde verificado por orquestador: `TenantFilterConventionTests` 5/5 (+ `EntityWithoutOrganizationId_IsUntouched`, `NullTenantContext_MatchesNothing`, `SharedModelCache_FilterReEvaluatedPerContextInstance` — demuestra que el filtro enraizado en el contexto no congela tenant por cache de modelo). Sin BD real: model building + `ToQueryString`.
- [x] 3.4 (DB) `DbContext` + `IEntityTypeConfiguration` + design-time factory + selector `Database__Provider`; convención índice/filtro `OrganizationId`; **sin tablas/migración** (P1); verificar 3.3 en verde y `dotnet ef migrations list` vacío-controlado. ✅ `TenantModelConvention` (filtro `(Guid?)e.OrganizationId == context.CurrentTenantId` + `HasIndex` por reflexión; no pisa filtros explícitos; owned omitidas), puerto `ITenantContext` (Application, sin EF), `NullTenantContext` (sin contexto ⇒ 0 filas, nunca "todas"), design-time factory con puerto muerto Port=1, `dotnet-ef` local fijado 8.0.11 (`backend/.config/dotnet-tools.json`, MIT — declarado en plan §9). Verificado por orquestador: build 0 warnings, 86/86 (`Requires!=docker`), format 0, `migrations list` → "No migrations were found" en Postgres-defecto y `Sqlite`. Sqlite dev/test con gate Production (parámetro `environmentName` → config → env vars; 3.5 debe pasar `builder.Environment.EnvironmentName`); pin mitigación `SQLitePCLRaw.bundle_e_sqlite3 3.0.5` (Apache-2.0, GHSA-2m69-gcr7-jv3q) aprobado y declarado. ⚠️ Nota: el manifest de herramientas locales vive en `backend/` — documentar en quickstart 6.2 que `dotnet ef` se ejecuta desde ahí (desde la raíz cae al global 7.0.1).
- [x] 3.5 (BE) `ITenantContext` resuelto en Api (claim `tenant_id`, validación `X-Tenant-Slug`) + tests negativos `TenantHeader_MismatchWithToken_Returns403` y `Token_WithoutTenantClaim_OperationDenied`; verificar verdes. ✅ Verificado por orquestador (HEAD f0c2954 + entrega): `JwtTenantContext` (autoridad = claim de identidad autenticada; null si sin token/claim/inválido ⇒ convención EF 0 filas), `TenantHeaderConsistencyMiddleware` tras `UseStatusCodePages` (403 ProblemDetails localizado), composición ANTES de infra (`TryAddScoped` cede), `builder.Environment.EnvironmentName` pasado a `AddFixedfyInfrastructure`. Tests tenancy 9+4 (incl. `TenantQueryParameter_IsNotAuthority`, unidad de fallos seguros) + `TenantContext_ApiHost_ResolvesJwtDerivedImplementation`. ⚠️ Desviación aceptada (P1): validación X-Tenant-Slug es claim-vs-cabecera (sin tablas); lookup real → spec 003. Test-auth vía `IStartupFilter`+`ConfigureTestServices` (Confirm 05: `builder.Configure()` reemplaza la tubería — verificado empíricamente por el agente).

## 4. Cuotas, validación CQRS y semilla (spec: quota-guard)

- [x] 4.1 (BE) Tests: `NoOpQuotaGuard_AnyTenant_AlwaysAllows`, `MockBillingProvider_LimitReached_DeniesWithQuotaExceeded`, y test de arquitectura `Ticketing_NoBillingReference`; verificar rojos. ✅ Rojo por compilación (CS0234 Billing ausente) + e2e rojo. `TicketingBillingBoundary{Scanner,Tests}` 4 casos: escaneo hoy vacuo-honesto (no hay Ticketing, P1) con guard anti-verde-vacuo probado con muestras (token `billing` case-insensitive post-stripeo de comentarios, detección por ruta o namespace); reutiliza `LayerPurityScanner.StripComments` (private→internal).
- [x] 4.2 (BE) `IQuotaGuard` (Application) + `NoOpQuotaGuard`/Mock (Infrastructure) + registro condicional por `Billing:Enabled/Provider`; verificar 4.1 en verde. ✅ Firma exacta del delta (bool) + `QuotaExceededException{Code}`; `NoOpQuotaGuard`, `MockBillingProvider` (contadores por tenant×mes UTC vía `IDateTimeProvider`, `RecordTicketCreated` solo en el concreto, sin persistencia), `AddFixedfyBilling` gate DIFERIDO (mismo patrón hosts de prueba), OCP sin `if provider==` en consumidores, claves `Billing:Mock:*` (defectos 100/10 MiB), appsettings `Enabled=false` defecto. 403 `{code:"QuotaExceeded"}` vía `IExceptionHandler` que fija status ANTES de escribir (hoyo net8 documentado: el writer no toca el status) + título localizado + trace-id; `Type` externo ignorado por el writer — el contrato viaja en `code`. Tests: Billing 8 + e2e 3 (incl. rollover mensual, aislamiento entre tenants, composiciones inválidas fallan al resolver). Suite 127/127, build 0 warnings, format 0 — verificado por orquestador post-entrega (cubre el csproj de Application sin re-verificar por el agente).
- [ ] 4.3 (BE) Tests `ValidationBehavior_CommandWithValidationErrors_HandlerNeverRuns` (e igual para Queries) + integración 400; verificar rojos.
- [ ] 4.4 (BE) `ValidationBehavior` MediatR global + `AddValidatorsFromAssembly` + pipeline (correlación, logging); verificar 4.3 en verde.
- [ ] 4.5 (BE) Seed Development/Test-only (`test-tenant`, `admin@fixedfy.test`) + test `Seed_ProductionEnvironment_DoesNotRun`; verificar verde.

## 5. Observabilidad (spec: observability)

- [ ] 5.1 (BE) Test `SerilogSink_RequestWithPii_LogsWithoutPii` (sink de memoria con email/token/cuerpo) — rojo.
- [ ] 5.2 (BE) Serilog JSON con enriquecedores `traceId/tenantId/userId` + filtros de redacción; verificar 5.1 en verde.

## 6. Docker y ejecución local (US-1)

- [ ] 6.1 (ORQ) `deploy/docker-compose.yml` (api+postgres+mailhog, TLS dev) + `Dockerfile.api`; verificar `docker compose up` y `GET /health/ready` → 200 desde el host (smoke).
- [ ] 6.2 (BE) Quickstart verificado paso a paso contra el README §7; actualizar README si falta algo (docs en el mismo PR).

## 7. Frontend web (WEB)

- [x] 7.1 (WEB) Scaffold Vite+React+TS estricto: router, providers (Query/Zustand/i18next), error boundary, layout con selector ES/EN visible; verificar `npm run build` + Vitest de render del shell. ✅ **verificado por orquestador**: build exit 0, lint exit 0, tests 6 ficheros/18 verdes, cobertura statements 100%/branches 73.7% (umbral 70%).
- [x] 7.2 (WEB) Generación `openapi-typescript`+`openapi-fetch` del api-client + check de sincronía en pipeline (regenerar = sin diff); verificar script ejecutado dos veces con el mismo hash. ✅ check:api-client OK SHA-256 idéntico (93e0f56f…); prueba negativa documentada por el agente (manipular schema.ts → exit 1). ⚠️ Regeneración contra swagger REAL = paso CI 9.x (habrá drift esperado por diseño).
- [x] 7.3 (WEB) `es.json`/`en.json` con las 6 keys de spec 001 §7 + test Vitest de cambio ES↔EN sin recarga; verificar verdes y coverage ≥70% umbral configurado. ✅ 6 keys exactas, parity test = espejo del job 9.2, umbral en vite.config. Zod/RHF omitidos adrede (sin formularios en 001 — AGENTS §9).

## 8. Móvil (MOB)

- [x] 8.1 (MOB) Scaffold Expo + Expo Router con SDK soportado seleccionado (justificado en PR), i18n `expo-localization` ES/EN y pantalla placeholder; verificar `npx expo start` sin errores y Jest de arranque. ✅ SDK 58 / RN 0.88.1 justificado; expo-doctor 20/20; export android smoke OK; **verificado por orquestador: Jest 4 suites 30/30, tsc exit 0, eslint exit 0**. `expo start` en dispositivo real queda `PENDING_DYNAMIC_TEST`.
- [x] 8.2 (MOB) Capa api-client generada compartida en enfoque + `session-store` placeholder (sin SecureStore real aún); verificar lint + tests Jest en verde. ✅ check-api-client SHA-256 idéntico en doble generación; session-store única puerta (SecureStore→spec 002); locales byte-idénticos al web.

## 9. CI y puertas (US-3)

- [ ] 9.1 (ORQ) `.github/workflows/ci.yml` completo: format → build → unit → integración dual-BD (Testcontainers Postgres+SQL Server) → web → móvil → license-check → i18n keys → docker build; verificar pipeline verde en un PR real (si el remoto no está, D7, se deja documentado el paso operativo).
- [ ] 9.2 (ORQ) Job i18n: comparación de sets de keys es/en (ausentes Y sobrantes); verificar que una key inventada rompe el job (prueba negativa).
- [ ] 9.3 (ORQ) License-check: `dotnet-project-licenses` + `npm license-checker` sobre lockfiles congelados (FluentAssertions 7.x, SPDX de Testcontainers=MIT corregido en plan §9); verificar job verde y `THIRD-PARTY-NOTICES.md` actualizado.
- [ ] 9.4 (BE) Cabeceras de seguridad en API (HSTS/X-Content-Type-Options/CORS allowlist dev) + decisión CSP del estático documentada e implementada en `deploy/` (resuelve D6); verificar test de headers y doc en README §11.

## 10. Verificación transversal

- [ ] 10.1 (ORQ) Verificación de conformidad spec↔código con el subagente `fixedfy-spec-verifier` sobre `specs/001` y los 5 deltas; sin hallazgos bloqueantes.
- [ ] 10.2 (ORQ) Verificación de seguridad con `fixedfy-security-verifier` + auditoría OWASP (`owasp-security-coordinator`) del scaffold; críticos = cero.
- [ ] 10.3 (ORQ) Definición de Hecho AGENTS §11: checklist completado con evidencia (coberturas ≥80/70, dual-BD en CI, OpenAPI, i18n, auditoría, `dotnet format`, ESLint).

## Workflow follow-up

- Sincronizar los deltas a `openspec/specs/` al archivar (`/openspec-sync-specs` o archive).
- Marcar `specs/001-bootstrap-monorepo/` como IMPLEMENTADA/VERIFICADA en su `tasks.md` local (la fuente de verdad funcional sigue ahí).
- Archive de la change solo tras 10.1–10.3 en verde (`/openspec-archive-change`).
- Unificar `mobile/fixtures/swagger.sample.json` y `frontend-web/fixtures/swagger.sample.json` a contenido idéntico antes de CI (puerta de sincronía de contratos T9.x; detectado por mobile-implementer).
- Anotar en PR 8.x: `npm install --legacy-peer-deps` en mobile (peer typescript^5 de openapi-typescript vs TS6 del SDK 58; solo tooling dev).
