# Design: ticketing-taxonomy (spec 005)

> Espeja `specs/005-ticketing-taxonomy/spec.md` (fuente de verdad funcional) y `plan.md`. Alcance proporcional al riesgo: CRUD multi-tenant de baja sensibilidad, sin PII, sin secretos, sin criptografía.

## 1. Componentes y capas

```
Fixedfy.Domain.Ticketing (nuevo)
  Aggregates: Category, Priority (raíces; mutación solo por métodos)
  ValueObjects: CategoryId, PriorityId, TaxonomyName(+NameKey), TaxonomyDescription, SortOrder
  Events: CategoryCreated/Updated, PriorityCreated/Updated
  Rules: TaxonomyDefaults (D5), límite 200 por tipo
Fixedfy.Application.Ticketing (nuevo)
  Ports: ICategoryRepository, IPriorityRepository (+ conteo para el límite)
  Queries: ListCategories, ListPriorities (con semilla perezosa todo-o-nada)
  Commands: CreateCategory, UpdateCategory, CreatePriority, UpdatePriority
  Validación: FluentValidation por comando/entrada
Fixedfy.Infrastructure
  Persistence: CategoryConfiguration, PriorityConfiguration, EfCategoryRepository, EfPriorityRepository,
               FixedfyDbContext (DbSets + convención de tenant), Migrations/AddTicketingTaxonomy
Fixedfy.Api
  Endpoints: CategoryEndpoints, PriorityEndpoints (finos) · Resources/TicketingTexts (ES/EN)
frontend-web
  features/taxonomy (nuevo) + api-client regenerado + i18n taxonomy.*
```

## 2. Contrato y flujos de datos

- Flujo de lectura: endpoint → policy `Authenticated` (membership activa en BD) → query handler → `ITenantContext.TenantId` (JWT) → repo con filtro global → semilla perezosa si el tenant no tiene entradas (misma transacción, relectura tras índice único) → 200.
- Flujo de mutación: endpoint → policy `Tenant:Configure` → command handler (validador FluentValidation) → raíz (`Create`/métodos) → repo → `SaveChanges` → auditoría (pipeline 003) → 201/200. El `TenantId` del comando lo rellena el handler desde `ITenantContext`; **ningún campo de tenant llega del cliente** (§15).

## 3. Límites de confianza y aislamiento multi-tenant

- Fuente de autoridad del tenant: claim `tenant_id` del JWT vía `ITenantContext` (003). El header `X-Tenant-Slug` se valida contra el token (middleware existente); esta spec no añade caminos alternativos.
- Defensas en capas (el filtro global no es la única): (1) filtro global EF por `OrganizationId` vía `TenantModelConvention`; (2) repos filtran siempre y **nunca** `IgnoreQueryFilters`; (3) `PATCH`/{id} resuelve dentro del tenant → `404` uniforme para inexistente y cross-tenant (sin oráculo); (4) tests negativos obligatorios (lista A sin entradas de B; `PATCH` cross-tenant 404).
- Autorización: lectura = `AuthenticatedPolicy` (cualquier membership activa; Agent/Reporter necesitan la lista para 006); mutación = `Tenant:Configure` (solo TenantAdmin). Sin permisos nuevos: el catálogo de 003 ya lo contiene y el fail-closed estructural (fallback policy) se mantiene intacto.
- Gates heredados sin cambios: `PasswordChangeRequired`, `TwoFactorRequired` (004) y `ActiveMembership` aplican a los endpoints nuevos por las políticas existentes.

## 4. Persistencia y cambio de esquema

- Tablas nuevas aditivas con `OrganizationId` NOT NULL → la convención aplica filtro global + índice de apoyo automáticamente. Índice único `(OrganizationId, NameKey)` por tabla: la unicidad de nombres es **insensible a mayúsculas y espacios** mediante la clave normalizada derivada en Domain (no depende de collations — dual-BD seguro).
- `NameKey` se recalcula en cada renombrado (Domain); la colisión la detecta el índice (defensa final) y el handler la traduce a `409 *DuplicateName`.
- Límite 200 por tipo: conteo en la misma transacción del comando (evita carrera de límite); la regla vive en Domain (agregado/colector) y la aplica Application.
- Sin backfill (tablas vacías); sin `EnsureCreated`; migración agnóstica probada dual-BD.

## 5. Threat modeling proporcional

| Amenaza | Control | Evidencia |
|---|---|---|
| Lectura/edición cross-tenant | Filtro global + repos + 404 uniforme + tests negativos | Integración Api.Tests dual-BD |
| Mutación sin permiso | Política `Tenant:Configure` + fallback deny-by-default de 003 | Test 403 por rol |
| Inyección en nombres/descripción | FluentValidation (longitudes, forma) + parametrización EF (sin SQL crudo) | Unit + validadores |
| Carrera de semilla → duplicados | Índice único `(OrganizationId, NameKey)` + relectura | Integración dual-BD |
| Abuso de límites (basura masiva) | Límite 200/tipo/tenant → `422 TaxonomyLimitExceeded` | Unit + integración |
| Fuga en auditoría/logs | Diff solo con cambios de taxonomía (sin PII por diseño); Serilog sin PII (001) | Scan de diffs (patrón 004) |

Controles ASVS 5.0.0 L2 aplicables: autorización a nivel de recurso y por permiso, validación de todas las entradas, gestión de errores uniforme (404 sin oráculo), auditoría de eventos de seguridad/negocio. Los IDs exactos se contrastan en la fase de auditoría (los deltas no inventan referencias).

## 6. Decisiones registradas

- **D1–D4 aprobadas por el usuario** (2026-12-16): proyectos per-context; modelo mínimo desactivable; lazy seed; web admin sin móvil.
- **D5 (orquestador, ratificable)**: defaults semilla en español (datos editables del tenant, no etiquetas UI).
- **Unicidad por `NameKey`** en lugar de collation CI del motor: portabilidad dual-BD (Postgres/SQL Server difieren en collations por defecto).
- **Lectura sin paginación**: acotada por la regla de límite 200; se documenta en OpenAPI.

## 7. Riesgos residuales y observabilidad

- Residuales: ninguno conocido crítico; la reasignación de incidencias a categorías desactivadas se decide en 006/007 (fuera de alcance aquí).
- Observabilidad: auditoría de mutaciones con acciones `TaxonomySeeded/Category*/Priority*`; logs estructurados existentes; health checks intactos.

## 8. Estrategia de pruebas

Domain unit ≥80% · Application unit (handlers, validadores, semilla) · Api integración dual-BD (flujos, aislamiento, 404 uniforme, índice único bajo doble GET) · Web Vitest+RTL ≥70% · `dotnet format` y lint limpios. Referencias: spec §8; criteria de tasks T1–T5.
