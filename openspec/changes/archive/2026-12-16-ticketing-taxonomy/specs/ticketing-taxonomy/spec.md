# Delta de especificación: ticketing-taxonomy

## Purpose

Define la primera capacidad del contexto Ticketing: taxonomía configurable por organización con agregados `Category` y `Priority` (unicidad de nombre por tenant, desactivación sin borrado físico, límite de 200 entradas por tipo), lectura para cualquier member activo con semilla perezosa de defaults del producto al primer GET de un tenant vacío, mutaciones exclusivas del `TenantAdmin` bajo el permiso `Tenant:Configure`, y auditoría/i18n/contrato observable de toda mutación.

## ADDED Requirements

### Requirement: Aggregados de taxonomía por tenant con unicidad y desactivación

El sistema SHALL gestionar `Category` y `Priority` como agregados raíz por organización con nombre único por tenant (clave normalizada `NameKey` + índice único), `Priority.SortOrder` entero 1..100, descripción opcional ≤500 en categorías, y desactivación/reactivación como única forma de "eliminación" (sin borrado físico); un tenant no puede superar 200 entradas por tipo (`TaxonomyLimitExceeded`).

#### Scenario: Creación con unicidad por tenant
- **GIVEN** un `TenantAdmin` con `Tenant:Configure`
- **WHEN** `POST /api/v1/categories {name, description?}` con un nombre cuyo `NameKey` ya existe en el tenant (activa o inactiva, p. ej. `software` vs `Software`)
- **THEN** `409 CategoryDuplicateName` y nada se crea; auditado `CategoryCreated` solo en el caso de éxito

#### Scenario: Límite por tenant
- **GIVEN** 200 entradas existentes del tipo
- **WHEN** `POST` de otra
- **THEN** `422 TaxonomyLimitExceeded` (conteo en la misma transacción)

#### Scenario: Desactivación sin borrado
- **GIVEN** una categoría del tenant
- **WHEN** `PATCH /api/v1/categories/{id} {is-active: false}`
- **THEN** `200` con `is-active: false` y `updated-at` fijado; la fila persiste; auditado `CategoryUpdated` con diff

#### Scenario: Validación de forma
- **GIVEN** nombre vacío/>100, descripción >500 o `sort-order` fuera de 1..100
- **WHEN** `POST`/`PATCH`
- **THEN** `400` (FluentValidation) con ProblemDetails ES/EN

### Requirement: Lectura y semilla perezosa de defaults

El sistema SHALL permitir `GET /api/v1/categories` y `GET /api/v1/priorities` a cualquier miembro con membership activa (Agent/Reporter incluidos), devolviendo todas las entradas del tenant (incluidas inactivas) — categorías por nombre, prioridades por `sort-order` y nombre, sin paginación — y SHALL sembrar los defaults del producto (5 categorías; 4 prioridades con orden 1..4, en español, editables por el Admin) en la primera lectura de un tenant sin entradas, de forma idempotente.

#### Scenario: Semilla en primer GET
- **GIVEN** un tenant sin ninguna categoría
- **WHEN** un miembro llama `GET /api/v1/categories`
- **THEN** `200` con las 5 categorías default creadas en esa transacción; auditado `TaxonomySeeded`; eventos `CategoryCreated` emitidos

#### Scenario: Semilla todo-o-nada e idempotente
- **GIVEN** un tenant con alguna categoría (aunque sea una) y dos GET paralelos sobre un tenant vacío
- **WHEN** se listan
- **THEN** el tenant con una entrada no recibe defaults; en el vacío el índice único absorbe la carrera y ambas respuestas son `200` con exactamente un juego de defaults

#### Scenario: Aislamiento de lectura
- **GIVEN** un miembro del tenant A y entradas del tenant B
- **WHEN** `GET /api/v1/categories`
- **THEN** ninguna entrada de B aparece (filtro global + repos; test negativo obligatorio)

### Requirement: Mutaciones exclusivas del Admin con autorización por permiso

El sistema SHALL exigir el permiso existente `Tenant:Configure` (solo `TenantAdmin`, catálogo de 003 sin cambios) para `POST`/`PATCH` de categorías y prioridades, y SHALL responder `404` uniforme (sin oráculo) cuando el recurso no existe o pertenece a otro tenant.

#### Scenario: Mutación sin permiso
- **GIVEN** un Agent o Reporter autenticado
- **WHEN** `POST`/`PATCH` en cualquiera de los recursos
- **THEN** `403` (fallback deny-by-default de 003 intacto)

#### Scenario: Recurso ajeno o inexistente
- **GIVEN** un id de otra organización o inexistente
- **WHEN** `PATCH /api/v1/priorities/{id}`
- **THEN** `404 PriorityNotFound` idéntico en ambos casos; nada se modifica

#### Scenario: Gates heredados
- **GIVEN** un TenantAdmin con `PasswordChangeRequired` o sin 2FA obligatoria configurada
- **WHEN** llama a cualquier endpoint nuevo de taxonomía
- **THEN** `403 PasswordChangeRequired` / `403 TwoFactorRequired` respectivamente (comportamiento heredado sin cambios)

### Requirement: Auditoría, i18n y contrato observable

El sistema SHALL auditar toda mutación y la semilla (`TaxonomySeeded`, `CategoryCreated/Updated`, `PriorityCreated/Updated`) con tenant/actor/diff/at vía el pipeline de 003, SHALL localizar los ProblemDetails de los errores nuevos en ES/EN (`CategoryDuplicateName`, `PriorityDuplicateName`, `TaxonomyLimitExceeded`, `CategoryNotFound`, `PriorityNotFound`) y SHALL publicar los endpoints en OpenAPI/Swagger con ejemplos, regenerando el api-client web.

#### Scenario: Auditoría de mutaciones
- **GIVEN** cualquier mutación exitosa (creación, edición, desactivación, semilla)
- **WHEN** se inspecciona `AuditLog`
- **THEN** existe entrada con tenant, actor, acción, entidad, diff y timestamp; el diff no contiene PII (no la hay por diseño)

#### Scenario: Contrato y cliente web sincronizados
- **GIVEN** los endpoints implementados
- **WHEN** se genera `swagger.json` y el api-client web
- **THEN** los tipos de `features/taxonomy` no contienen `any` ni `fetch` suelto; ejemplos presentes en Swagger
