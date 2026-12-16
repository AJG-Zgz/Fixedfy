# Spec 005: Ticketing — Taxonomía configurable (categorías y prioridades)

> **Estado**: APROBADA (2026-12-16, por el usuario; decisiones D1–D4 aprobadas en la misma sesión, D5 ratificada con la aprobación).
> **Rama prevista**: `feat/specs-005-ticketing-taxonomy` · PR pequeño con `Closes specs/005`.
> **Referencia**: `docs/roadmap-mvp.md` Fase 2, primera spec. Depende de: 001 (plataforma), 003 (identity-tenancy-rbac, fusionada 2026-12-11). Es paralelizable con 004 — esta spec arranca tras el cierre de 004.
> **Áreas**: backend (Domain/Application/Infrastructure/Api, **contexto Ticketing nuevo**) + frontend-web (pantalla de administración). **Fuera: móvil** (consumirá la API en 006, regla §2.2 del roadmap: el valor vertical móvil llega con el formulario de creación de incidencias).
> **Tamaño**: S.

## 1. Contexto

- **Bounded context**: `Ticketing` (primera spec del contexto; nacen sus proyectos).
- **Problema / motivación**: 006 (`ticketing-create-incident`) necesita que una incidencia lleve categoría y prioridad. La taxonomía debe ser **configurable por tenant** (cada organización define las suyas) con **defaults semilla** para que un tenant nuevo pueda crear incidencias sin configurar nada antes.
- **Decisiones aprobadas por el usuario (2026-12-16)**:
  - **D1 — Proyectos por contexto**: código en proyectos nuevos `Fixedfy.Domain.Ticketing` y `Fixedfy.Application.Ticketing` (réplica del patrón de 003/004 con `Fixedfy.Domain.Identity`/`Fixedfy.Application.Identity`), referenciados desde `Fixedfy.Infrastructure` y `Fixedfy.Api`; `Fixedfy.sln` actualizada.
  - **D2 — Modelo mínimo desactivable**: `Category{nombre, descripción?, activo}` y `Priority{nombre, orden, activo}`. **Sin** color, iconos ni campos SLA (010 cuelga `SlaPolicy` a prioridad+categoría). **Sin borrado físico nunca**: solo `is-active` (los incidentes de 006+ referencian por FK; preservar integridad e historial). Unicidad de nombre **por tenant** (clave normalizada `NameKey` + índice único dual-BD).
  - **D3 — Lazy seed al primer uso**: si el tenant no tiene ninguna categoría (o prioridad), el primer `GET` las siembra (idempotente, sin tocar el código archivado de 003). El aprovisionamiento de 003 queda intacto.
  - **D4 — Áreas**: backend + web admin (pantalla de settings). El móvil fuera (consume en 006).
- **Decisión propia del orquestador (a ratificar con la aprobación de esta spec)**:
  - **D5 — Idioma de los defaults**: los nombres semilla son **datos del tenant** (editables), no etiquetas de UI; se siembran en **español** (idioma base del producto) con nombres estables: categorías `Hardware`, `Software`, `Redes y conectividad`, `Cuentas y accesos`, `Otro`; prioridades `Baja` (orden 1), `Media` (2), `Alta` (3), `Crítica` (4). El `TenantAdmin` puede renombrarlas; no se marca ninguna como "no eliminable".
- **Fuera de alcance**: reglas de SLA (010), uso de la taxonomía en incidencias (006), Kanban/colores (011), reordenación por drag&drop (el `sortOrder` se edita por campo), jerarquía de categorías (árbol), i18n por entrada de taxonomía, móvil, cuotas billing (`IQuotaGuard` no se toca: ninguna mutación de esta spec crea recursos facturables).

## 2. Actores y permisos

| Actor | Alcance en esta spec |
|---|---|
| **TenantAdmin** | CRUD de categorías y prioridades de **su** organización (permiso existente `Tenant:Configure`, catálogo de 003 — sin permisos nuevos). |
| **Agent / Reporter** | **Lectura** de la lista (necesitan elegir categoría/prioridad al crear una incidencia en 006); sin mutaciones. |
| **Anónimo / sin membership activa** | Nada (fallback policy de 003: negación por defecto + gates `PasswordChangeRequired` y `TwoFactorRequired` aplican igual que al resto del negocio). |

Autorización idéntica al patrón de 003: políticas por permiso evaluadas **contra la membership en BD por petición** (`TenancyAuthorizationHandler`); el tenant se deriva **siempre** del JWT (`tenant_id`), jamás de un valor del cliente (AGENTS.md §15).

## 3. Modelo de dominio

Contexto `Ticketing`, proyectos nuevos (D1). Dos **raíces de agregado** independientes y pequeñas (una transacción = un agregado):

- **`Category`** (`Fixedfy.Domain.Ticketing`): `Id` (VO `CategoryId`), `OrganizationId`, `Name` (VO `TaxonomyName`), `Description` (VO `TaxonomyDescription`, opcional, ≤500), `NameKey` (derivado normalizado, persistido para índice único), `IsActive` (bool), `CreatedAt`, `UpdatedAt?`.
- **`Priority`**: `Id` (VO `PriorityId`), `OrganizationId`, `Name` (`TaxonomyName`), `NameKey`, `SortOrder` (VO `SortOrder`: entero 1..100, base del orden de presentación; empates se rompen por `NameKey`), `IsActive`, `CreatedAt`, `UpdatedAt?`.
- **VO `TaxonomyName`**: longitud 1..100, trim; `NameKey` = forma normalizada (trim + mayúsculas invariantes) con la que se comparan duplicados — comparación de duplicados **independiente de mayúsculas y espacios** sin depender de collations del motor (dual-BD).
- **`TaxonomyDefaults`** (estático, Domain): definición de los defaults semilla de D5 (regla de negocio del producto; la escritura la hace Application vía los comandos de semilla).
- **Eventos de dominio**: `CategoryCreated`, `CategoryUpdated`, `PriorityCreated`, `PriorityUpdated` (los consumidores llegan con 009; en 005 solo se emiten). La **semilla** es una creación de categorías/prioridades normales: emite los mismos eventos de creación (sin evento propio).
- **Reglas de dominio (síntesis)**:
  1. No existe borrado físico: la única "eliminación" es `Deactivate()`/`Reactivate()` (D2); renombrar una entrada inactiva está permitido.
  2. Dos entradas del mismo tenant (categorías entre sí; prioridades entre sí) no pueden compartir `NameKey` (arbitrado por índice único de BD — unicidad global de la pareja; el Domain lo valida de forma optimista contra el repo).
  3. Un tenant no puede superar **200** entradas totales por tipo (categorías ≤200, prioridades ≤200; activas o no) → `TaxonomyLimitExceeded` (regla en Domain, defendida en Application con el conteo del repo).
  4. `SortOrder` fuera de 1..100 es rechazado por el VO (validación de forma en FluentValidation + invariante en Domain).
- **Prohibiciones**: sin `DbContext` en Api/Application; sin SQL específico de motor; Ticketing **no** referencia Identity ni Billing (consume `ITenantContext` del puerto de Application, no el tipo de Identity); la taxonomía no conoce incidencias.

## 4. Historias de usuario (Given/When/Then)

### US-1: Semilla perezosa de defaults (D3)

- **Given** un tenant recién provisionado **sin** ninguna categoría
- **When** cualquiera de sus miembros con sesión activa llama `GET /api/v1/categories`
- **Then** `200` con las 5 categorías de D5 creadas en esa misma transacción (auditado `TaxonomySeeded` con acción y actor de la operación; los eventos `CategoryCreated` se emiten); la respuesta **ya contiene** los defaults.
- **Given** dos peticiones `GET /categories` en paralelo sobre el mismo tenant vacío
- **When** ambas intentan sembrar
- **Then** el índice único `(OrganizationId, NameKey)` absorbe la carrera: exactamente **un** juego de defaults; la petición perdedora relee y responde `200` sin error (idempotente).
- **Given** un tenant con **alguna** categoría (aunque sea una sola creada por el Admin)
- **When** `GET /categories`
- **Then** **no** se siembra nada (la semilla es todo-o-nada por tenant, no rellena faltantes).
- **Given** un tenant sin prioridades
- **When** `GET /api/v1/priorities`
- **Then** mismas reglas con las 4 prioridades de D5 (independiente de la semilla de categorías).

### US-2: Listar taxonomía

- **Given** un Actor/Reporter/Agent autenticado con membership activa de su tenant
- **When** `GET /api/v1/categories` (o `/priorities`)
- **Then** `200` con **todas** las entradas del tenant (incluidas inactivas, con `is-active`) ordenadas: categorías por nombre (`NameKey`), prioridades por `sort-order` y luego nombre; sin paginación (listas acotadas por la regla 3); cuerpo kebab-case `{id, name, description?, sort-order?, is-active, created-at}`.
- **Given** un miembro del tenant A
- **When** `GET /categories`
- **Then** **jamás** aparecen entradas del tenant B (filtro global EF + filtro en repos; test de aislamiento obligatorio).

### US-3: Crear categoría / prioridad (Admin)

- **Given** un `TenantAdmin` con `Tenant:Configure`
- **When** `POST /api/v1/categories {name, description?}`
- **Then** `201 Created` + `Location: /api/v1/categories/{id}` con el cuerpo creado; auditado `CategoryCreated` con diff.
- **Given** el mismo Admin
- **When** `POST /api/v1/priorities {name, sort-order}`
- **Then** `201` + `Location` análogos; auditado `PriorityCreated`.
- **Given** un nombre ya existente en el tenant (mismo `NameKey`, activa o inactiva, p. ej. `software` vs `Software`)
- **When** `POST` (categorías o prioridades)
- **Then** `409 CategoryDuplicateName` / `409 PriorityDuplicateName` (ProblemDetails ES/EN); nada se crea.
- **Given** la entrada número 201 del tipo
- **When** `POST`
- **Then** `422 TaxonomyLimitExceeded` (regla de dominio 3; el conteo se hace dentro de la transacción para evitar carrera de límite).
- **Given** un Actor/Agent/Reporter (sin `Tenant:Configure`)
- **When** `POST` a cualquiera de los dos recursos
- **Then** `403` (política de permiso; negación por defecto estructural de 003 intacta).

### US-4: Editar / desactivar / reactivar (Admin)

- **Given** una categoría existente del tenant
- **When** `PATCH /api/v1/categories/{id} {name?, description?, is-active?}` (cualquier combinación parcial)
- **Then** `200` con el cuerpo actualizado; `UpdatedAt` fijado; auditado `CategoryUpdated` con diff (los cambios de `name` recalculan `NameKey` y re-validan unicidad → `409 CategoryDuplicateName` si choca).
- **Given** `is-active: false`
- **When** `PATCH`
- **Then** la entrada queda inactiva (invisible para formularios de 006, visible para el Admin en la lista); **nada se borra**.
- **Given** una prioridad
- **When** `PATCH /api/v1/priorities/{id} {name?, sort-order?, is-active?}`
- **Then** mismas reglas (`409 PriorityDuplicateName`, `SortOrder` validado 1..100).
- **Given** un id inexistente **o de otro tenant**
- **When** `PATCH`
- **Then** `404` **idéntico** en ambos casos (sin oráculo de existencia cross-tenant; test de aislamiento obligatorio).
- **Given** un cuerpo vacío o sin campos aplicables
- **When** `PATCH`
- **Then** `400` (validación FluentValidation).

## 5. API

Todos con ProblemDetails RFC7807 localizado ES/EN, kebab-case JSON, validación FluentValidation, gates de 003 heredados (`PasswordChangeRequired`, `TwoFactorRequired`, `ActiveMembership`):

| Método y ruta | Auth | Éxito | Errores |
|---|---|---|---|
| `GET /api/v1/categories` | sesión (membership activa) | `200 [{id, name, description?, is-active, created-at}]` | 401 · 403 (sin membership activa) |
| `POST /api/v1/categories` | `Tenant:Configure` | `201 + Location` | 400 · 401 · 403 · 409 `CategoryDuplicateName` · 422 `TaxonomyLimitExceeded` |
| `PATCH /api/v1/categories/{id}` | `Tenant:Configure` | `200` | 400 · 401 · 403 · 404 · 409 `CategoryDuplicateName` |
| `GET /api/v1/priorities` | sesión (membership activa) | `200 [{id, name, sort-order, is-active, created-at}]` | 401 · 403 |
| `POST /api/v1/priorities` | `Tenant:Configure` | `201 + Location` | 400 · 401 · 403 · 409 `PriorityDuplicateName` · 422 `TaxonomyLimitExceeded` |
| `PATCH /api/v1/priorities/{id}` | `Tenant:Configure` | `200` | 400 · 401 · 403 · 404 · 409 `PriorityDuplicateName` |

Notas de contrato:
- `sort-order` (camel→kebab en el JSON) solo en prioridades; `description` solo en categorías.
- Sin paginación (regla de dominio 3 acota el tamaño); OpenAPI/Swagger actualizado con ejemplos (001) y el schema del delta.
- Cambios no breaking: recursos nuevos; nada del contrato de 002/003/004 se modifica.

## 6. Web (frontend-web)

- **Feature** `features/taxonomy/` (components, hooks, api) siguiendo el patrón de `features/users/`: pantalla **Configuración → Taxonomía** visible solo para `TenantAdmin` (UI gate por rol; la API ya protege por permiso).
- Dos pestañas/listas (categorías y prioridades): crear (formulario `react-hook-form + zod`), editar en línea (nombre, descripción/orden, estado), desactivar/reactivar con confirmación accesible. React Query keys `['categories', tenant]` / `['priorities', tenant]`; invalidación tras mutación.
- Estado inactivo mostrado con estilo diferenciado; el formulario de 006 filtrará por `is-active` (fuera de esta spec).
- i18n ES/EN (claves §7), a11y AA (labels, contraste, focus visible), cliente **api-client generado** desde `swagger.json` actualizado (nunca `fetch` suelto, nunca `any`).
- Tests Vitest + RTL del feature (≥70% del nuevo código): render de listas, crear, editar, desactivar, errores 409/422 mapeados a mensajes `t()`, paridad i18n.

## 7. i18n keys (ES/EN, paridad en CI)

- **Backend** (`TicketingTexts` nuevo en `Fixedfy.Api/Resources`): `CategoryDuplicateName`, `PriorityDuplicateName`, `TaxonomyLimitExceeded`, `CategoryNotFound`, `PriorityNotFound` (+ acción de auditoría `TaxonomySeeded`).
- **Web**: `taxonomy.*` (título, pestañas, crear, editar, desactivar, reactivar, confirmación, errores por código ProblemDetails).

## 8. Tests de aceptación (mínimos)

- **Domain (unit, ≥80%)**: invariantes de `Category`/`Priority` (crear, renombrar, desactivar, reactivar), VO `TaxonomyName`/`SortOrder`/`TaxonomyDescription`, regla de límite 200, `NameKey` estable; cobertura nueva ≥80%.
- **Application (unit)**: handlers list/seed/create/update; semilla todo-o-nada; errores US-1…US-4; validadores FluentValidation; `TenantId` tomado del `ITenantContext` (nunca de la petición); sin DbContext en Application.
- **Integración (Api, dual-BD Postgres + SQL Server)**: flujos US-1…US-4 completos; idempotencia de semilla ante carrera (dos GET paralelos → 1 juego de defaults); **aislamiento**: tenant A no ve/ni puede editar entradas de B (lista sin entradas ajenas; `PATCH` cross-tenant → 404); migración en ambos motores; filtro global intacto; regeneración de `swagger.json` y api-client sincronizados.
- **Seguridad negativa**: sin `Tenant:Configure` → `403` en mutaciones; sin sesión → `401`; `PATCH` de id ajeno → `404` sin filtrar existencia; diffs de auditoría sin PII (la taxonomía no contiene PII por diseño); rate-limit de login/refresh de 002 sin regresión.
- **Web (Vitest+RTL ≥70%)**: pantalla admin con las interacciones de §6; paridad i18n ES/EN.

## 9. Auditoría y observabilidad

- Toda mutación (seed, create, update) pasa por el pipeline de auditoría de 003 (`AuditLog{tenant, actor, action, entity, diff, at}`): acciones `TaxonomySeeded`, `CategoryCreated`, `CategoryUpdated`, `PriorityCreated`, `PriorityUpdated` — diff sin datos personales (no hay).
- Lecturas: sin auditoría (patrón de 003); logs Serilog JSON con `traceId/tenantId/userId` sin PII.
