# Delta de especificación: ticketing-create-incident

## Purpose

Define la creación y lectura de incidencias del contexto Ticketing: agregado `Incident` con referencia humana por tenant, estado inicial `Open`, categoría/prioridad activas de la taxonomía, guardas de cuota vía `IQuotaGuard`, lista paginada compartida del tenant y detalle, con auditoría e i18n del contrato.

## ADDED Requirements

### Requirement: Creación de incidencia con referencia única por tenant

El sistema SHALL permitir `POST /api/v1/incidents {title, description, category-id, priority-id}` (permiso `Incident:Create`) creando la incidencia con estado `open`, referencia única por tenant `INC-NNNNNN` generada desde un contador atómico por organización (defensa final: índice único `(OrganizationId, Reference)`, reintentos ante carrera), auditando `IncidentCreated` y evaluando `IQuotaGuard.AllowCreateTicket` antes de crear (NoOp con `Billing:Enabled=false`; superación → `403 QuotaExceeded`).

#### Scenario: Creación exitosa
- **GIVEN** un member activo con `Incident:Create` y categoría/prioridad válidas
- **WHEN** `POST /api/v1/incidents`
- **THEN** `201 Created` + `Location: /api/v1/incidents/{id}` con `{id, reference, title, description, status: "open", category-id, category-name, priority-id, priority-name, created-by, created-by-email, created-at}`; auditado `IncidentCreated`; evento `IncidentCreated` emitido

#### Scenario: Cuota agotada
- **GIVEN** `Billing:Enabled=true` con cuota mensual agotada
- **WHEN** `POST`
- **THEN** `403` problem+json `{code: "QuotaExceeded"}` sin consumir contador ni crear nada

#### Scenario: Concurrencia del contador
- **GIVEN** dos creaciones paralelas sobre el tenant
- **WHEN** ambas resuelven
- **THEN** exactamente 2 incidencias con referencias consecutivas (`INC-000001`, `INC-000002`) sin duplicados, en Postgres y SQL Server

#### Scenario: Validación de forma
- **GIVEN** título vacío/>150 o descripción vacía/>10.000
- **WHEN** `POST`
- **THEN** `400` con ProblemDetails ES/EN por campo

### Requirement: Categoría y prioridad activas del tenant

El sistema SHALL aceptar la creación solo si `category-id` y `priority-id` existen, están activos y pertenecen al tenant del contexto; inexistente, ajeno o inactivo SHALL responder `422 InvalidCategory` / `422 InvalidPriority` de forma idéntica en todos esos casos (sin oráculo cross-tenant).

#### Scenario: Taxonomía inválida
- **GIVEN** una `category-id` inexistente, de otro tenant o inactiva
- **WHEN** `POST`
- **THEN** `422 InvalidCategory` con la misma respuesta en los tres casos; nada se crea ni se consume cuota

#### Scenario: Prioridad inválida
- **GIVEN** una `priority-id` inválida (inexistente/ajena/inactiva)
- **WHEN** `POST`
- **THEN** `422 InvalidPriority` idéntico en todos los casos

### Requirement: Lista paginada compartida del tenant

El sistema SHALL permitir `GET /api/v1/incidents?page&pageSize` (permiso `Incident:View`) a cualquier member activo devolviendo TODAS las incidencias del tenant ordenadas por `created-at` descendente, con cabecera `X-Total-Count`, paginación validada (página ≥1, pageSize 1..100, defaults 1/20) y items sin descripción; y SHALL responder `400` ante parámetros de paginación inválidos.

#### Scenario: Lista con total
- **GIVEN** incidencias existentes en el tenant
- **WHEN** `GET /api/v1/incidents?page=1&pageSize=20`
- **THEN** `200` con `{items, page, page-size}` ordenado por `created-at` DESC y `X-Total-Count` exacto; items `{id, reference, title, status, category-id, category-name, priority-id, priority-name, created-by, created-by-email, created-at}` sin `description`

#### Scenario: Paginación inválida
- **GIVEN** `page=0`, `pageSize=0` o `pageSize>100`
- **WHEN** `GET`
- **THEN** `400` con ProblemDetails ES/EN

#### Scenario: Aislamiento de lectura
- **GIVEN** un member del tenant B
- **WHEN** `GET /api/v1/incidents`
- **THEN** ninguna incidencia del tenant A aparece (filtro global + repos; test negativo obligatorio)

### Requirement: Detalle uniforme sin oráculo

El sistema SHALL permitir `GET /api/v1/incidents/{id}` (permiso `Incident:View`) devolviendo el cuerpo completo (incluida `description`) y SHALL responder `404 IncidentNotFound` idéntico cuando el recurso no existe o pertenece a otro tenant.

#### Scenario: Detalle exitoso
- **GIVEN** una incidencia del tenant y un member activo
- **WHEN** `GET /api/v1/incidents/{id}`
- **THEN** `200` con el cuerpo completo (incluida `description`) y enriquecimiento de taxonomía y creador por join

#### Scenario: Recurso ajeno o inexistente
- **GIVEN** un id de otra organización o inexistente
- **WHEN** `GET`
- **THEN** `404 IncidentNotFound` idéntico en ambos casos; sin filtrar ids ajenos

### Requirement: Web y móvil para crear, listar y ver

El sistema SHALL ofrecer en web formulario de creación (con selectores de taxonomía solo activos), lista paginada y detalle read-only mostrando la descripción como texto plano seguro (sin HTML ni `innerHTML`), y en móvil crear + lista + detalle online; ambos SHALL consumir el api-client generado del contrato kebab con operationIds camel, con i18n ES/EN y paridad verificada.

#### Scenario: Web crea y ve
- **GIVEN** un Reporter en web
- **WHEN** crea una incidencia desde el formulario
- **THEN** la API responde `201` y la incidencia aparece en su lista y en el detalle; la descripción se renderiza como texto plano (nunca HTML)

#### Scenario: Móvil crea y ve
- **GIVEN** un Reporter en móvil
- **WHEN** crea una incidencia y la abre desde la lista
- **THEN** la creación y el detalle consumen el api-client móvil (sin `fetch` suelto ni secretos en bundle); navegación tipada de Expo Router

#### Scenario: Contrato y clientes sincronizados
- **GIVEN** los endpoints implementados y T8 completada
- **WHEN** se regeneran los api-clients web y móvil desde el fixture reconciliado
- **THEN** operationIds camel en todo el doc vivo, fixtures web/móvil idénticos, `check:api-client` en verde en ambos, tipos sin `any`
