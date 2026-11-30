# Design

## Context

Repositorio sin código (greenfield): solo gobernanza y specs. La fuente de verdad funcional es `specs/001-bootstrap-monorepo/` (spec + plan aprobados, decisiones P1–P6); este design condensa el "cómo" técnico de ese plan para el flujo OpenSpec. Stack fijado por `AGENTS.md`/README: .NET 8 + Clean/DDD/CQRS, EF Core agnóstico dual (Postgres/SQL Server), React+TS, Expo, REST+JWT+OpenAPI, 100% OSS.

## Goals / Non-Goals

**Goals:**
- Esqueleto compilable y ejecutable de las 4 capas + 2 frontends + compose, con las puertas de CI ya operativas desde el primer PR.
- Convenciones vivas y testeadas (no solo documentadas): ProblemDetails, kebab-case, traceId, sin PII en logs, filtro de tenant por convención, `ValidationBehavior` global.

**Non-Goals:**
- Nada de negocio: sin entidades, migraciones con tablas (P1), auth real (002), endpoints de tenancy (003).
- No compartir código de runtime entre backend/web/móvil (solo contrato OpenAPI/tipos generados).

## Decisions

1. **Solución .NET con 4 proyectos + tests por capa** (`Fixedfy.Domain/Application/Infrastructure/Api` + `tests/`). Alternativa (un solo proyecto) descartada: AGENTS §2 exige límites de capa verificables por analizador de arquitectura.
2. **`Result` propio en Domain** para fallos de regla (422), frente a excepciones o FluentResults: sin dependencia nueva y coincide con el ejemplo de AGENTS §4. *(Pendiente confirmación D1b del usuario.)* **Nota de verificación 10.1:** en spec 001 el proyecto `Fixedfy.Domain` no contiene código (P1: sin entidades de negocio) y el tipo `Result` no se crea; se difiere a la primera spec con reglas de dominio (002/003) para no inventar superficie sin caso de uso. El `422` de la convención está cubierto hoy por `ProblemDetailsMiddlewareTests`.
3. **Validación**: `ValidationBehavior` MediatR propio en Application + `AddValidatorsFromAssembly`; los handlers no validan forma. Descartado `FluentValidation.MediatR` (descontinuado).
4. **Tenant**: `ITenantContext` se resuelve en Api (JWT `tenant_id` + validación de `X-Tenant-Slug`) y `Infrastructure` lo inyecta en `HasQueryFilter` por convención al modelar entidades con `OrganizationId`; en 001 solo hay test de contrato con entidad sintética.
5. **EF dual**: un solo `DbContext`, proveedor por `Database__Provider` + `IDesignTimeDbContextFactory`; SQLite solo dev/test. Dual-BD se prueba en CI con Testcontainers (P5); SQL Server en local queda fuera (riesgo RAM, D4).
6. **Cuotas**: registro condicional de `IQuotaGuard` (`NoOp` default / Mock dev) por options de configuración (OCP, sin `if provider==` en consumidores).
7. **Observabilidad**: Serilog JSON al stdout + middleware de correlación propio (`X-Trace-Id`); enriquecedores `tenantId/userId` desde `ITenantContext`/claims; test de sink de memoria anti-PII.
8. **Frontends**: Vite+React 18 (layout ES/EN, providers, error boundary) y Expo Router skeleton; api-client generado con `openapi-typescript`+`openapi-fetch` desde `/swagger/v1/swagger.json`, con check de sincronía en CI (regenera y compara hash).
9. **CI**: GitHub Actions (pendiente confirmación D7), jobs en orden AGENTS §10; licencias vía `dotnet-project-licenses` + `npm license-checker`; i18n-check compara **sets de keys** es/en (no solo existencia).
10. **Cabeceras de seguridad**: middleware en `Fixedfy.Api` para API (HSTS/X-Content-Type) y CSP del estático web documentada en `deploy/` *(D6 resuelta en 9.4)*.

## Risks / Trade-offs

- [SQL Server Testcontainers en CI local del dev consume >3 GB en una máquina de 6 GB] → dual-BD solo en CI; perfil `docker-postgres-only` para desarrollo (alineado P5, a cerrar en D4).
- [Drift api-client ↔ swagger] → job de CI regenera y falla si hay diff; PRs pequeños por contrato.
- [Filtro global EF eludible (`IgnoreQueryFilters`, SQL crudo)] → convención + test de contrato ahora; auditoría de caminos de omisión con datos reales en 003; gate OWASP por fase.
- [Licencias transitivas inesperadas al congelar lockfiles] → license-check en la T de andamiaje, antes de mergear cualquier feature.
- [Health/ready anonimato] → sin detalles internos ni rutas; 503 genérico; riesgo residual aceptado para probes (documentado en spec).
- [Expo SDK "compatible" puede divergir del listado inicial 52.x] → seleccionar SDK soportado al implementar y justificar en PR (plan §9).

## Migration Plan

Verde total: no hay despliegue previo. Orden de aterrizaje: ramas `feat/specs-001-*` → PR pequeños por bloque (repo/CI → backend → datos/cimientos → compose/seed → web → móvil → CI dual-BD) → `main`. Reversión = revert del PR (sin datos ni schema). Git + remoto + protección de `main` se establecen en la primera tarea (P3; pasos operativos documentados si el agente no tiene permisos).

## Seguridad y trazabilidad OWASP (maestro de los deltas)

Mapeo de los requisitos de specs a la baseline (`.opencode/security/OWASP-SECURITY-BASELINE.md`); los auditores contrastarán IDs exactos de ASVS 5.0.0 durante la auditoría 10.2:

| Capacidad / requisito | Control transversal baseline | Nota |
|---|---|---|
| api-foundation: errores RFC7807 sin detalles | Gestión de errores sin exposición interna | test host de prueba |
| api-foundation: Swagger solo Development | Superficie de API / documentación expuesta | verificación por entorno |
| api-foundation: health 503 sin secretos | Logs/respuestas sin información interna | probes anónimos, riesgo residual aceptado |
| multi-tenant-foundation (todos) | Aislamiento entre tenants (§6) + origen confiable del contexto | 003 añade pruebas A-no-ve-B con datos |
| data-platform: pureza de capas | Protección contra inyección (consultas parametrizadas) | analizador de arquitectura en CI |
| data-platform: seed condicional | Gestión de secretos / credenciales por defecto | prohibido en producción |
| quota-guard: 403 QuotaExceeded | Autorización a nivel de recurso / abuso de API | sin filtrar límites de otros tenants |
| observability (todos) | Logs sin credenciales, tokens ni PII | sink de memoria en tests |
| CI 9.3–9.4 | Cadena de suministro; cabeceras/HSTS/CORS | license-check + test de headers |

## Open Questions

- ~~D6 exacta: ¿la CSP del bundle web se sirve desde `Fixedfy.Api` o solo desde el contenedor de estáticos en `deploy/`?~~ **RESUELTA (tarea 9.4, doc en deploy/README.md + README §11)**: cada servidor emite la CSP del contenido que sirve — la API la suya; la del bundle estático la emitirá el servidor de estáticos en spec 015 (en 001 la web solo corre bajo vite dev).
- ~~D7: organización/remote GitHub para `ci.yml` y rama protegida.~~ **RESUELTA (30-nov, con confirmación del usuario)**: remoto `github.com/AJG-Zgz/Fixedfy` (público para habilitar protección con el plan Free), `main` protegida con los 7 contexts de CI obligatorios (`strict`), PR #1 (`fix(tenant): ... CR-P1`) mergeado con 7/7 jobs verdes. La protección exige PR verde para todo cambio futuro desde `28d2931`.
- D8 (hallazgo T4.4, no bloquea 001): MediatR 12 **no pasa `INotification` por los behaviors** del pipeline — cuando lleguen los domain events (spec 002/003) decidir publisher custom vs. wrapper con validación/correlación. Además: `AddFixedfyMessaging` escanea ensamblados explícitos (Application+Api) — ampliar la lista o convención cuando haya más; y `ValidateOnBuild`/`ValidateScopes` en el host es candidato para las puertas de CI 9.x.
- D9 (hallazgo T9.4, no bloquea 001): `AllowedHosts:"*"` sigue abierto — decidir allowlist de Host con spec 002 (junto a rate-limit/replay). Y la CSP de la UI Swagger usa `'unsafe-eval'` solo en Development (Swashbuckle 6.6 incrusta scripts); eliminarlo exigiría servir la UI con assets externos — decisión consciente aplazada.
- Ninguna altera specs ni la descomposición de tasks: se resuelven dentro de sus tareas correspondientes (git, deploy y spec 002/003).
