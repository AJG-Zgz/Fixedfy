# Plan — Spec 001: Bootstrap del monorepo y plataforma base

> Deriva de `spec.md`, aprobada por el usuario. Este plan concreta la estructura técnica; aún no autoriza implementación hasta crear y revisar `tasks.md`.

## 1. Bounded contexts y capas tocadas

| Contexto | Domain | Application | Infrastructure | Api | Web | Mobile |
|---|---|---|---|---|---|---|
| Plataforma (no es un bounded context de negocio) | cimientos sin entidades de negocio | puertos compartidos y pipeline MediatR mínimo | EF Core, proveedores DB, health checks, storage local, logging, quota guards | ASP.NET Core, health, Swagger, ProblemDetails, trace | shell React, router, providers e i18n | scaffold Expo Router e i18n |
| Billing (solo abstracciones preparatorias) | No se crean agregados Billing | `IQuotaGuard` y contrato mínimo del proveedor si se necesita para el NoOp | `NoOpQuotaGuard`, Mock para dev/test, configuración condicional | Sin endpoints Billing | — | — |

No hay funcionalidad Ticketing ni entidad de dominio real en esta spec. El scaffold preserva las dependencias `Domain → Application → Infrastructure → Api`; los clientes web/móvil dependen exclusivamente del contrato OpenAPI.

## 2. Agregados y entidades

- **Raíz de agregado**: ninguna en 001.
- **Entidades hijas**: ninguna.
- **Value Objects inmutables**: no se crean VOs de negocio en esta spec; `TicketId`, `IncidentStatus` y `StorageKey` quedan para sus features respectivas.
- **Invariantes / reglas**:
  - El proyecto Domain no referencia otros proyectos de Fixedfy ni infraestructura.
  - Application define puertos/casos de uso y no referencia EF Core ni ASP.NET Core.
  - Infrastructure implementa los puertos; Api compone dependencias y mantiene controllers/endpoints finos.
  - `IDateTimeProvider` expone UTC y permite sustituir el reloj en tests.
  - Pipeline MediatR de Application registra globalmente un `ValidationBehavior` propio (sin paquete comunitario) que ejecuta `IValidator<TRequest>` de FluentValidation para **Commands y Queries** antes del handler; un fallo de validación aborta el handler y se mapea a `400` RFC7807. Los validators viven junto a cada caso de uso; los handlers no contienen lógica de validación de entrada.
  - `Billing:Enabled=false` registra `NoOpQuotaGuard`, que permite la operación sin requerir tablas Billing.
  - No se crean tablas ni migración inicial vacía: la primera migración se introduce con el primer modelo persistente aprobado.

## 3. Eventos de dominio y flujo entre contextos

| Evento | Lo emite | Lo consume | Acción del consumidor |
|---|---|---|---|
| Ninguno en 001 | — | — | Se deja configurado el mecanismo in-process de MediatR para specs futuras. |

`IQuotaGuard` vive en Application y se implementa en Infrastructure. No se crea referencia de Ticketing a Billing; no se implementa `QuotaExceeded` aquí.

## 4. Contrato API (detalle de implementación)

La superficie API de esta spec contiene solo endpoints operativos públicos; no se agregan endpoints CRUD de negocio.

| Endpoint | Implementación | Autorización | Respuesta / errores |
|---|---|---|---|
| `GET /health/live` | Health check de proceso sin dependencias | Anónimo | `200 {"status":"healthy"}`. No consulta BD ni storage. |
| `GET /health/ready` | Health checks registrados para base de datos y `IFileStorage` | Anónimo | `200` si están listos; `503` si un check falla. Respuesta de health `application/health+json`, sin stack trace ni secretos. |
| `GET /` | Endpoint informativo que devuelve nombre, versión y URLs relativas | Anónimo | `200` según el JSON de `spec.md`. |
| Swagger UI / OpenAPI | Swashbuckle, habilitado solo en Development por configuración | Anónimo en Development | `/swagger` y `/swagger/v1/swagger.json`; no publicar UI en producción por defecto. |

- No requieren comandos MediatR ni FluentValidation al no aceptar datos de negocio.
- `GET /health/ready` debe ejecutar checks con timeout acotado y no exponer connection strings, rutas locales ni detalles de excepciones.
- Configurar serialización JSON kebab-case para contratos API y ProblemDetails RFC7807. Documentar los códigos comunes `400/401/403/404/409/422`; los endpoints de health conservan su contrato especializado `503`.
- No aplica paginación en 001; las colecciones futuras usarán `?page&pageSize` y `X-Total-Count`.
- No incluir endpoint artificial de error/validación en el producto para probar RFC7807. Cubrir el mapeo con tests de middleware/servicios o un host de prueba exclusivo del proyecto de tests.

## 5. Datos y migraciones

- Crear la solución .NET 8 con proyectos `Fixedfy.Domain`, `Fixedfy.Application`, `Fixedfy.Infrastructure`, `Fixedfy.Api` y proyectos de test separados por capa.
- Configurar EF Core mediante `IEntityTypeConfiguration`, `IDesignTimeDbContextFactory` y selector por `Database__Provider` (`Postgres`, `SqlServer`, `Sqlite` solo dev/test), sin acoplar Domain/Application a un proveedor.
- **No generar migración ni tablas en esta spec**. No usar `EnsureCreated`; las migraciones empiezan cuando una spec aprobada agrega el primer agregado persistente.
- Preparar el mecanismo de tenant para filtros globales (`ITenantContext`, claim `tenant_id`, `X-Tenant-Slug`, `OrganizationId`) sin tablas ni endpoints de tenancy. Testear el registro/convención de filtrado para entidades que tengan `OrganizationId`; el test de aislamiento con datos reales corresponde a spec 003.
- Configurar `IDateTimeProvider` en UTC. El tipo para importes/moneda se define al introducir la primera entidad monetaria, no se agrega tabla/campo ahora.
- Seed solo de desarrollo: `test-tenant` y `admin@fixedfy.test` con contraseña del seed indicada en `AGENTS.md`; el seed se condiciona explícitamente al entorno Development/Test. Nunca ejecutar en producción.
- Compose: API, Postgres y Mailhog; no incluye SQL Server. CI levanta Postgres y SQL Server con Testcontainers para pruebas de integración.
- Health readiness debe poder comprobar `IFileStorage` local sin exponer rutas. Las comprobaciones de proveedores externos se diseñan para no realizar escrituras destructivas.

## 6. Frontend web y móvil

- **Web** (`frontend-web/`): scaffold React + TypeScript + Vite, React Router, React Query, Zustand, i18next, error boundary y layout básico con selector visible ES/EN. Añadir pantalla inicial informativa sin funcionalidad de negocio. Configurar cliente tipado desde OpenAPI con `openapi-typescript` + `openapi-fetch`; no crear llamadas `fetch` de feature.
- **Móvil** (`mobile/`): scaffold Expo + Expo Router, rutas iniciales, configuración de idioma ES/EN con `expo-localization` y placeholder de inicio. No implementar login, escritura offline, outbox, push ni SecureStore en esta spec; corresponden a specs posteriores.
- **API client**: documentar/automatizar generación desde `/swagger/v1/swagger.json`; el pipeline debe validar que el cliente está sincronizado o regenerarlo de forma determinista.
- Mantener paquetes independientes. No compartir código de runtime entre backend, web y móvil; compartir contrato OpenAPI/tipos generados.

## 7. i18n

- Backend: `.resx` neutral + cultura inglesa/española para ProblemDetails genéricos disponibles en el scaffold.
- Web/móvil: `es.json` + `en.json` con todas las keys de `spec.md`; español es idioma inicial.
- El layout web permite cambiar idioma sin recargar la aplicación. Móvil detecta el idioma del dispositivo y permite conservar una selección explícita si el scaffold ya incluye una preferencia simple.
- Añadir un check de CI que compare las keys (no solo existencia de los dos archivos) y falle ante key ausente o extra no sincronizada.
- Los textos de health JSON son valores de protocolo (`healthy`, `degraded`), no copy localizado; el cliente traduce su presentación mediante las keys declaradas.

## 8. Auditoría y seguridad

- No hay mutaciones de negocio en 001; no se crea tabla `AuditLog`. Reservar el punto de extensión MediatR/EF para que la auditoría real se incorpore en spec 003 junto con datos tenant.
- Logs Serilog estructurados JSON con `traceId`, `tenantId`, `userId` cuando estén disponibles. No registrar headers de autorización, cookies, tokens, cuerpos HTTP ni PII.
- Añadir tests de redacción/no inclusión de valores sensibles con sink de memoria. No usar email real en datos de prueba.
- Secretos y connection strings solo mediante variables de entorno o secret manager; `.env` local gitignored y `.env.example` con valores ficticios/no funcionales.
- CORS con allowlist de orígenes de desarrollo configurable, nunca `*` con credenciales. HTTPS en perfiles dev/documentación Compose; headers seguros apropiados sin bloquear Swagger en Development.
- En CI, permiso mínimo de `GITHUB_TOKEN`, no imprimir secretos y no ejecutar despliegue desde forks. Configurar `main` protegida en el proveedor Git cuando haya remoto; si el agente carece de permisos, dejar procedimiento operativo documentado.
- No incluir secretos reales ni credenciales reutilizables. La contraseña de seed dev es conocida/documentada solo para entorno local y se prohíbe el seed en producción.

## 9. Dependencias nuevas

Versiones objetivo según README/spec aprobada. El primer PR debe resolver versiones exactas compatibles con .NET 8, Node 20 y el SDK Expo elegido, generar lockfiles y verificar licencias/transitivas antes de instalar. No se agrega dependencia con licencia no permitida; alternativa OSS se vuelve a evaluar si el SPDX publicado no coincide.

| Dependencia | Versión objetivo | Licencia SPDX | Por qué / alternativa OSS evaluada |
|---|---|---|---|
| .NET SDK / ASP.NET Core | .NET 8 LTS del entorno | MIT | Stack aprobado; framework de plataforma .NET. |
| EF Core + proveedor PostgreSQL + proveedor SQL Server | 8.x | MIT | EF agnóstico y dos motores requeridos; se evita SQL por proveedor en Domain/Application. |
| Proveedor SQLite EF Core (`Microsoft.EntityFrameworkCore.Sqlite`) | 8.0.11 (igual que Npgsql/SqlServer instalados) | MIT | Aprobada por orquestador 2026-11-29: exigida por el delta data-platform ("Sqlite solo en dev/test"); el selector la rechaza en Production. Solo apoyo dev/test, sin tablas en esta fase (P1). |
| `SQLitePCLRaw.bundle_e_sqlite3` (cabecera de familia del proveedor SQLite) | 3.0.5 | Apache-2.0 | Aprobada por orquestador 2026-11-29: mitigación NU1903 (GHSA-2m69-gcr7-jv3q / CVE-2025-6965, High) — EF 8.0.11 arrastra `lib.e_sqlite3` 2.1.6 sin parche en la familia 2.x; 3.0.5 trae SQLite nativo 3.53.4 (≥3.50.2) vía `Microsoft.Data.Sqlite` drop-in. No se desactiva el audit. Atribución/notice en 9.3 si el license-check lo exige. |
| Herramienta local `dotnet-ef` (`backend/.config/dotnet-tools.json`) | 8.0.11 | MIT | Solo dev/design-time (fija versión coincidente con EF runtime; evita el desajuste 7.0.x observado). No se empaqueta ni despliega; `migrations add`/`database update` siguen prohibidos hasta su change (AGENTS.md §8). |
| MediatR | 12.x objetivo | Apache-2.0 | Mediación y eventos in-process exigidos por arquitectura. Verificar versión/licencia publicada antes de fijar. **Congelado 30-11 por orquestador: MediatR 12.4.1 (Apache-2.0)** en Application (T4.3/T4.4). |
| Microsoft.Extensions.Logging.Abstractions | 8.0.2 | MIT | Congelado 30-11 (T4.4): logging sin PII del `ValidationBehavior` propio; solo Abstractions — el guard de pureza de capas sigue verde. |
| Microsoft.Extensions.DependencyInjection | 8.0.1 | MIT | Congelado 30-11: **solo** Application.Tests (`BuildServiceProvider`); no es dependencia de producto. |
| FluentValidation + FluentValidation.DependencyInjectionExtensions | 11.x/12.x objetivo (verificar SPDX al congelar) | Apache-2.0 | Validación backend por convención; `ValidationBehavior` MediatR propio en Application (sin paquetes comunitarios obsoletos); `AddValidatorsFromAssembly` para registrar validators. **Congelado 30-11 por orquestador: 11.11.0 ambos (Apache-2.0)** — restore verificado. |
| Serilog + sink consola JSON | 3.x/4.x objetivo | Apache-2.0 | Logging estructurado; revisar licencias de paquetes transitivos. |
| Swashbuckle.AspNetCore | 6.x objetivo | MIT | OpenAPI/Swagger requerido. |
| xUnit + FluentAssertions + Testcontainers | 2.x / 7.x / 3.x objetivo | Apache-2.0 | Tests y Testcontainers dual-BD. Fijar FluentAssertions 7.x solo tras validar paquete/licencia; no usar v8+ sin aprobación OSS expresa. |
| React + TypeScript + Vite + React Router | React 18.x; resto compatible con Node 20 | MIT | Stack web aprobado en README. |
| React Query + Zustand + i18next + zod + react-hook-form | 5.x / 5.x / 23.x / 3.x / 7.x objetivo | MIT | Estado, i18n y formularios tipados del shell web. |
| openapi-typescript + openapi-fetch | Versiones compatibles actuales al congelar lockfile | MIT | Generación y consumo tipado del contrato REST; alternativa manual descartada para evitar drift. |
| Vitest + Testing Library | 2.x / 16.x objetivo | MIT | Tests web. |
| Expo SDK + Expo Router + expo-localization | SDK compatible con React Native elegido | MIT | Scaffold móvil. El SDK 52.x listado inicialmente se tratará como referencia, no como requisito de versión antigua: seleccionar SDK soportado por el entorno al implementar y justificar en el PR. |
| Sonar / action de CI y herramientas license-check | versiones fijadas por digest/versión en workflow | OSS/por verificar | `dotnet-project-licenses`, `npm license-checker` y Sonar según infraestructura disponible; no asumir licencia gratuita/OSS para servicio Sonar propietario, y no bloquear el MVP por integración de servicio no autorizada. |

Las dependencias y licencias efectivamente instaladas se documentan en `THIRD-PARTY-NOTICES.md` cuando aplique y deben pasar la política de `AGENTS.md` y su job de CI.

**Mecanismo de excepciones (30-nov, auditoría 10.2):** `scripts/licenses-exceptions.json` es el registro nominal (paquete+licencia+motivo) de permisivas no-OSI inevitables (familia BlueOak, Unlicense, CC-BY-4.0 en el árbol de Expo). El gate solo exime lo listado; una licencia nueva no listada rompe CI. Revisar en cada upgrade de SDK/EF.

## 10. Estrategia de tests

- **Unit (Domain/Application)**: reloj UTC sustituible; `NoOpQuotaGuard` siempre permite; selección/registro de proveedor por configuración; redacción de logs; mapeo común de errores a RFC7807; `ValidationBehavior` (Commands y Queries): un `IValidator` con fallos aborta el handler (`Handler_Nunca_Ejecuta`) y produce `ValidationFailed` mapeado a `400` ProblemDetails. Cobertura de los proyectos Domain/Application ≥80% sobre código ejecutable de esta spec.
- **Integración dual-BD**: `HealthReady_DbAndStorageUp_Returns200WithChecks` y `HealthReady_DatabaseDown_Returns503Degraded` con PostgreSQL y SQL Server en Testcontainers. No verificar migración/modelo como si existieran tablas: probar que el contexto arranca y health check detecta conexión; Sqlite es solo apoyo dev/test si está configurado.
- **Aislamiento tenant**: test de convención/filtro global para entidades con `OrganizationId` y `ITenantContext`; documentar que el test de integración A-no-ve-B con entidades reales se exige en spec 003.
- **API**: test `SwaggerJson_Exists_AndVersionsV1`; prueba de contrato de endpoints públicos y `ProblemDetails_ValidationFailure_Returns400Rfc7807` en host de test, sin exponer endpoint de test en el producto.
- **Web**: Vitest + RTL; render del shell, cambio ES↔EN y traducciones completas. La meta ≥70% se aplica al código frontend cubierto por el scaffold; configurar reporte y umbral.
- **Móvil**: Jest para configuración i18n, carga inicial y render de ruta. E2E Detox/Maestro no es requisito de esta spec bootstrap; fijar herramienta en plan de feature de flujo móvil.
- **CI/Compose**: smoke test que construye y levanta API + Postgres + Mailhog, verifica readiness; job i18n compara diccionarios; license-check procesa dependencias directas/transitivas; build de Docker API.
- Naming backend `Method_Scenario_Expected`. Los tests de scripts CI tienen nombres descriptivos y artefactos de diagnóstico sin secretos.

## Secuencia de implementación propuesta (para `tasks.md`)

1. Repo/git, estructura monorepo y contratos de CI/licencias.
2. Solución .NET + capas vacías + composición, configuración y health/API/OpenAPI.
3. EF agnóstico sin tablas, `IDateTimeProvider`, tenant context/filter convention, quota guard y logging seguro.
4. Dockerfile/Compose dev, seed Development-only, smoke tests.
5. Scaffold web con layout e i18n, cliente OpenAPI generado.
6. Scaffold móvil e i18n.
7. Workflow CI dual-BD, web/móvil, license-check, cobertura y build Docker; documentación/quickstart.

La numeración TDD debe poner cada test antes de la implementación a la que da cobertura; esta secuencia no sustituye ese orden dentro de cada bloque.
