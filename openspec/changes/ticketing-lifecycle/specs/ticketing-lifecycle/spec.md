# Delta de especificación: ticketing-lifecycle

## Purpose

Define el ciclo de vida de la incidencia: transiciones ITIL con matriz de roles y conflictos deterministas, asignación manual y round-robin por categoría, comentarios públicos e internos con visibilidad por permiso, y timeline auditable proyectado en el detalle.

## ADDED Requirements

### Requirement: Transiciones de estado con matriz de roles y conflictos

El sistema SHALL permitir `POST /api/v1/incidents/{id}/transition {to}` con la máquina `Open→InProgress→Resolved→Closed` y `Resolved→Open` (reapertura; `Closed` terminal), aplicada por Agent/TenantAdmin en todos los casos válidos y por Reporter solo para `Resolved→Closed` (confirmación de cierre) y `Resolved→Open`; transición inválida o en conflicto paralelo SHALL responder `409 Incident.InvalidTransition` de forma determinista.

#### Scenario: Transición válida por Agent
- **GIVEN** un Agent y una incidencia `Open`
- **WHEN** `transition {to: "in-progress"}`
- **THEN** `200` con `status: "InProgress"`; auditado `IncidentStateChanged` con diff `{from, to}`; evento `IncidentStateChanged` emitido; visible en el timeline

#### Scenario: Máquina inválida
- **GIVEN** una incidencia `Closed` (o cualquier salto no permitido por la matriz)
- **WHEN** `transition {to: "open"}`
- **THEN** `409 Incident.InvalidTransition` y nada se modifica

#### Scenario: Reporter confirma cierre y reabre
- **GIVEN** un Reporter y una incidencia `Resolved`
- **WHEN** `transition {to: "closed"}` y después (tras reabrir) `transition {to: "open"}`
- **THEN** ambas aplican (`Closed`, luego `Open`) auditadas con su actor; `Open→InProgress` del mismo Reporter → `403`

#### Scenario: Conflicto paralelo
- **GIVEN** dos transiciones paralelas sobre la misma incidencia
- **WHEN** ambas resuelven
- **THEN** exactamente una aplica (update condicional por estado previo); la perdedora recibe `409` sin estado corrupto, en Postgres y SQL Server

#### Scenario: Recurso ajeno o inexistente
- **GIVEN** un id de otra organización o inexistente
- **WHEN** `transition`/`assign`/`comments`/`GET`
- **THEN** `404 IncidentNotFound` uniforme (sin oráculo)

### Requirement: Asignación manual y round-robin por categoría

El sistema SHALL permitir `POST /api/v1/incidents/{id}/assign` a holders de `Incident:Assign` de forma manual (`assignee-id` de member Agent/TenantAdmin activo del tenant, self-assignment incluido) o automática (`auto: true` → round-robin con contador atómico por `(OrganizationId, CategoryId)` sobre el pool de Agents activos ordenados por antigüedad); asignar sobre una incidencia ya asignada SHALL responder `409 Incident.AlreadyAssigned`; asignee inválido → `422 Incident.InvalidAssignee` uniforme; pool vacío → `422 Incident.EmptyAgentPool`.

#### Scenario: Asignación manual
- **GIVEN** un Agent y una incidencia sin asignar
- **WHEN** `assign {assignee-id}` de un Agent/Admin activo del tenant
- **THEN** `200` con `assigned-to`/`assigned-at`; auditado `IncidentAssigned`; evento emitido

#### Scenario: Round-robin rota el pool
- **GIVEN** un pool de 2 Agents activos y dos asignaciones `auto` consecutivas de la misma categoría
- **WHEN** ambas resuelven
- **THEN** los asignados son distintos y consecutivos según el contador (rotación), en Postgres y SQL Server

#### Scenario: Asignación sobre asignada
- **GIVEN** una incidencia ya asignada
- **WHEN** `assign` (manual o auto)
- **THEN** `409 Incident.AlreadyAssigned` sin modificar

#### Scenario: Asignee o pool inválidos
- **GIVEN** un `assignee-id` Reporter/inactivo/ajeno, o un tenant sin Agents activos
- **WHEN** `assign`
- **THEN** `422 InvalidAssignee` (uniforme) / `422 EmptyAgentPool` respectivamente

### Requirement: Comentarios públicos e internos con visibilidad por permiso

El sistema SHALL permitir `POST /api/v1/incidents/{id}/comments {body, is-internal?}` a holders de `Incident:Comment` (`201` + `Location`), marcando `is-internal` solo holders de `Incident:CommentInternal` (Reporter que lo envía → `403`); los comentarios internos SHALL ser visibles solo para Agent/TenantAdmin en el detalle y timeline; comentar sobre `Closed` SHALL responder `409`; y el diff de auditoría SHALL NOT contener el body.

#### Scenario: Comentario público
- **GIVEN** un Reporter y una incidencia `Open`
- **WHEN** `comments {body}`
- **THEN** `201` + `Location: /api/v1/incidents/{id}/comments/{commentId}`; visible para todos los members; auditado `IncidentCommented` sin body en el diff

#### Scenario: Comentario interno y visibilidad
- **GIVEN** un Agent que comenta `is-internal: true` y un Reporter que después lee el detalle
- **WHEN** `GET /api/v1/incidents/{id}`
- **THEN** el interno y su entrada de timeline NO aparecen para el Reporter (aparecen para Agent/Admin); Reporter con `is-internal: true` → `403`

#### Scenario: Comentarios bloqueados en Closed
- **GIVEN** una incidencia `Closed`
- **WHEN** `POST comments`
- **THEN** `409 Incident.InvalidTransition` (D8); body vacío/>5.000 → `400`

### Requirement: Timeline auditable en el detalle

El sistema SHALL incluir en `GET /api/v1/incidents/{id}` un `timeline` (≤50 entradas DESC, `{at, action, actor-email, summary}`) proyectado de los `AuditLog` de la incidencia (creación, transiciones, asignaciones, comentarios), con actor-email resuelto por join tenant-scoped y entradas de comentarios internos filtradas por permiso; y SHALL extender la lista con `assigned-to`.

#### Scenario: Timeline proyectado
- **GIVEN** una incidencia con creaciones/transiciones/asignaciones/comentarios
- **WHEN** un Agent pide el detalle
- **THEN** `200` con `timeline` DESC (máx. 50) con actor-email y `summary` estructurado (nunca diff crudo); la lista incluye `assigned-to`

#### Scenario: Sin fuga de internos
- **GIVEN** comentarios internos existentes
- **WHEN** un Reporter pide el detalle
- **THEN** sus entradas de timeline y comentarios no aparecen (misma respuesta que si no existieran)

### Requirement: Web y móvil para transicionar, asignar, comentar y ver timeline

El sistema SHALL ofrecer en web acciones de transición visibles según estado+rol, panel de asignación (manual y round-robin), comentarios con marca "Interno" solo para holders de `Incident:CommentInternal`, timeline en el detalle y chip de estado extendido con `assigned-to` en la lista; y SHALL ofrecer en móvil transiciones, comentarios y timeline read-only; ambos SHALL consumir el api-client regenerado desde el fixture canónico con i18n ES/EN y descripciones como texto plano seguro.

#### Scenario: Web actúa según estado y rol
- **GIVEN** un Agent en el detalle de una incidencia `Open`
- **WHEN** usa las acciones disponibles
- **THEN** puede iniciar trabajo, asignarse (manual/auto) y comentar (público e interno); un Reporter en la misma incidencia ve solo sus acciones permitidas (confirmar cierre/reabrir desde Resolved, comentar público)

#### Scenario: Móvil transiciona y comenta
- **GIVEN** un Agent en móvil
- **WHEN** transiciona y comenta desde el detalle
- **THEN** las mutaciones consumen el api-client móvil; los comentarios se pintan como texto plano (assert anti-XSS); el timeline es read-only

#### Scenario: Contrato y clientes sincronizados
- **GIVEN** los endpoints implementados
- **WHEN** se regeneran los api-clients desde el fixture canónico
- **THEN** operationIds camel, `check:api-client` web y móvil en verde, tipos sin `any`
