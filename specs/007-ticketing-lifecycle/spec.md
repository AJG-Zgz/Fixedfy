# Spec 007: Ticketing — Ciclo de vida de la incidencia (transiciones, asignación, comentarios y timeline)

> **Estado**: APROBADA (2026-12-17, por el usuario; D1–D4 aprobadas en la misma sesión, D5–D12 ratificadas con la aprobación).
> **Rama prevista**: `feat/specs-007-ticketing-lifecycle` (creada desde `main` `e29257e`).
> **Referencia**: `docs/roadmap-mvp.md` Fase 2. Depende de: 003 (permisos, auditoría), 005 (taxonomía), **006 (Incident, contador, api-client)**.
> **Áreas**: backend (contexto Ticketing: Domain/Application/Infrastructure/Api) + frontend-web (acciones en lista/detalle + timeline) + mobile (transiciones y comentarios).
> **Tamaño**: L.

## 1. Contexto

- **Bounded context**: `Ticketing` (tercera spec). `IncidentStatus` nació en 006 diseñado para extenderse (solo `Open`); el catálogo de permisos de 003 ya contiene `Incident:Assign`, `Incident:Transition`, `Incident:Comment`, `Incident:CommentInternal` — **sin permisos nuevos**.
- **Problema / motivación**: 006 crea incidencias pero no las mueve. El slice del MVP exige: el Agent toma la incidencia del tablero, la trabaja, la resuelve dentro de SLA; el Reporter confirma el cierre o la reabre. Además la incidencia necesita conversación (pública/para el Reporter, interna entre Agents) y un historial visible en el detalle.
- **Decisiones aprobadas por el usuario (2026-12-17)**:
  - **D1 — `Resolved→Reopened` = transición que devuelve el ticket a `Open`** (sin estado `Reopened` propio; máquina de 4 estados: `Open`, `InProgress`, `Resolved`, `Closed`). El timeline distingue la reapertura.
  - **D2 — El Reporter confirma el cierre y reabre**: Agent/Admin hacen **todas** las transiciones; el Reporter puede además `Resolved→Closed` (confirma el cierre) y `Resolved→Open` (reabre), sobre cualquier incidencia del tenant (board compartido D3-006).
  - **D3 — Pool del round-robin = solo Agents activos** del tenant (los `TenantAdmin` se asignan manualmente; el pool es estable y predecible).
  - **D4 — Timeline = proyección de `AuditLog` en el detalle** (sin tabla nueva ni doble escritura; la auditoría de cada mutación ya existe por diseño).
- **Decisiones del orquestador (a ratificar con la aprobación)**:
  - **D5 — Máquina de estados cerrada**: `Open→InProgress→Resolved→Closed`; `Resolved→Open` (reapertura, D1); **`Closed` es terminal** (nada sale de `Closed`; la reapertura solo es posible desde `Resolved`). Transición inválida → `409 Incident.InvalidTransition`.
  - **D6 — Cierre automático fuera de alcance**: en 007 el cierre es siempre manual (Agent o Reporter confirmando). El auto-cierre configurable queda registrado para 010 (watcher SLA) o v1.1.
  - **D7 — Asignación sobre incidente ya asignado → `409 Incident.AlreadyAssigned`** (sin desasignación ni reasignación en MVP: minimal; se registra como posible mejora v1.1). Self-assignment permitido (un Agent puede asignarse a sí mismo).
  - **D8 — Comentarios bloqueados en `Closed`** → `409 Incident.InvalidTransition` (el historial queda congelado; consistente con D5). En `Open/InProgress/Resolved` sí se comenta.
  - **D9 — `Incident:CommentInternal`**: solo Agent/Admin pueden marcar `is-internal: true`; un Reporter que lo envía → `403` (semántica de permiso, no de forma). Un comentario sin marca es siempre público.
  - **D10 — Eventos para 009 (Notification)**: `IncidentStateChanged` (con From/To), `IncidentAssigned` (con AssigneeId), `IncidentCommented` (con IsInternal) — emitidos por la raíz; los consumidores llegan en 009.
- **Fuera de alcance**: notificaciones (009), SLA/escalado/auto-cierre (010), Kanban/filtros avanzados (011), adjuntos (008), offline móvil (013), edición/borrado de comentarios (v1.1), desasignación/reasignación (D7), render Markdown de comentarios (texto plano como 006).

## 2. Actores y permisos (catálogo 003, sin cambios)

| Acción | Reporter | Agent | TenantAdmin |
|---|---|---|---|
| Transiciones | `Resolved→Closed` y `Resolved→Open` | todas las válidas | todas las válidas |
| Asignar (manual/auto) | ❌ (`403`) | ✅ (`Incident:Assign`) | ✅ |
| Comentar público | ✅ (`Incident:Comment`) | ✅ | ✅ |
| Comentar interno (`is-internal`) | ❌ (`403`) | ✅ (`Incident:CommentInternal`) | ✅ |
| Ver timeline | ✅ (con `Incident:View`) | ✅ | ✅ |

Autorización por políticas de permiso evaluadas contra BD por petición (003); **la matriz de estados por rol vive en Domain** (D2), no en Api; el tenant se deriva del JWT; gates heredados intactos.

## 3. Modelo de dominio

- **`IncidentStatus`** (VO de 006, extensible por diseño): gana `InProgress`, `Resolved`, `Closed` (`Open` existente). Regla central en Domain: `IncidentStatus.CanTransitionTo(target)` sobre la matriz D5; rechaza estados desconocidos (fail-closed).
- **`Incident`** (raíz; las entidades hijas solo vía raíz — AGENTS §2):
  - Estado nuevo: `AssignedTo` (VO `ActorId`, nullable), `AssignedAt` (`DateTimeOffset?`).
  - Comportamientos: `StartProgress(clock)`, `Resolve(clock)`, `Close(clock)`, `Reopen(clock)`, `Assign(actorId, assigneeId, clock)`, `AddComment(authorId, body, isInternal, clock)` → `Result<IncidentComment>`. Cada mutación valida: existe → transición válida (D5) → **rol permitido lo evalúa Application** (Domain aplica la matriz D2 como parámetro `canConfirmClose/canReopen` — la pertenencia de rol no es conocimiento de Ticketing) → asignación libre (D7) → estado no `Closed` para comentar (D8). Emite eventos D10 con From/To.
  - **`IncidentComment`** (entidad hija, solo vía raíz): `Id` (VO `IncidentCommentId`), `AuthorId` (`ActorId`), `Body` (VO `CommentBody`: 1..5.000, trim — Markdown almacenado, texto plano en UI como 006 D2), `IsInternal` (bool), `CreatedAt`. Índice `(OrganizationId, IncidentId, CreatedAt)`.
- **Round-robin** (D3): contador por `(OrganizationId, CategoryId)` — tabla `AssignmentCounters` (mismo patrón atómico probado en 006: `ExecuteUpdate` + concurrency token + upsert). El pool lo resuelve Application con un puerto de membresías (`IAgentPoolResolver`: Agents activos del tenant ordenados por antigüedad de membership — `CreatedAt`, desempate `UserId`; estable y determinista). Índice del contador `mod count` → el asignado. Sin miembros en el pool (tenant sin Agents) → `422 Incident.EmptyAgentPool`.
- **Eventos de dominio** (D10): `IncidentStateChanged` (From/To/por), `IncidentAssigned` (Assignee), `IncidentCommented` (IsInternal/Author).
- **Timeline** (D4): `GET /{id}` incluye `timeline` = proyección de los `AuditLog` de la incidencia (acciones `IncidentCreated`, `IncidentStateChanged`, `IncidentAssigned`, `IncidentCommented`, orden DESC, últimos 50, actor-email resuelto por join tenant-scoped) — la auditoría ya registra diffs con From/To por el pipeline existente; la proyección es solo lectura.
- **Prohibiciones**: sin `DbContext` en Api/Application; Ticketing no conoce Identity (pool y emails por puertos); sin SQL de motor; sin PII en diffs (emails solo en la proyección del timeline de lectura, nunca en el diff).

## 4. Historias de usuario (Given/When/Then)

### US-1: Transición de estado

- **Given** un Agent con `Incident:Transition` y una incidencia `Open`
- **When** `POST /api/v1/incidents/{id}/transition {to: "in-progress"}`
- **Then** `200` con el cuerpo actualizado (`status: "InProgress"`); auditado `IncidentStateChanged` con diff `{from, to}`; evento `IncidentStateChanged` emitido; el timeline del detalle lo refleja.
- **Given** la misma incidencia en `Closed`
- **When** `transition {to: "open"}` (reabrir un cerrado)
- **Then** `409 Incident.InvalidTransition` (D5: `Closed` terminal; solo se reabre desde `Resolved`).
- **Given** un Reporter y una incidencia `Resolved`
- **When** `transition {to: "closed"}` (confirma el cierre) — Then `200` (`Closed`); auditado con actor Reporter.
- **Given** un Reporter y `Open→InProgress`
- **When** `transition`
- **Then** `403` (D2: el Reporter solo confirma cierre y reabre; la matriz de roles vive en Domain).
- **Given** dos transiciones paralelas sobre la misma incidencia
- **When** ambas resuelven
- **Then** exactamente una aplica (el cambio es `UPDATE … WHERE status = @from` — verificación de filas afectadas, patrón de 004/006; la perdedora → `409 Incident.InvalidTransition` sin estado corrupto).
- **Given** un id de otro tenant o inexistente
- **When** `transition`/`assign`/`comments`/`GET`
- **Then** `404 IncidentNotFound` uniforme (patrón 006).

### US-2: Asignación (manual y round-robin)

- **Given** un Agent/Admin y una incidencia `Open` **sin asignar**
- **When** `POST /{id}/assign {assignee-id}` con un userId de member **Agent o Admin activo** del tenant
- **Then** `200` (`assigned-to`, `assigned-at`); auditado `IncidentAssigned`; evento emitido; self-assignment permitido.
- **Given** `POST /{id}/assign {auto: true}` y una incidencia de categoría X sin asignar
- **When** round-robin
- **Then** `200` con el siguiente Agent del pool según el contador `(org, categoryId)`; dos asignaciones auto consecutivas de la misma categoría rotan el pool; auditado.
- **Given** una incidencia **ya asignada**
- **When** `assign` (manual o auto)
- **Then** `409 Incident.AlreadyAssigned` (D7).
- **Given** un `assignee-id` Reporter o inactivo o de otro tenant
- **When** `assign`
- **Then** `422 Incident.InvalidAssignee` (uniforme, sin oráculo).
- **Given** un tenant sin Agents activos
- **When** `assign {auto: true}`
- **Then** `422 Incident.EmptyAgentPool` (D3).
- **Given** un Reporter
- **When** `assign`
- **Then** `403` (`Incident:Assign`).

### US-3: Comentarios públicos e internos

- **Given** un Reporter y una incidencia `Open`
- **When** `POST /{id}/comments {body}` (sin marca)
- **Then** `201` + `Location: /api/v1/incidents/{id}/comments/{commentId}`; el comentario es público (visible para todos los members); auditado `IncidentCommented` (sin el body en el diff — solo longitud/hash-resumen; PII fuera).
- **Given** un Agent
- **When** `POST /{id}/comments {body, is-internal: true}`
- **Then** `201`; el comentario interno es visible para Agent/Admin en el detalle y el timeline, **jamás para Reporter** (filtrado por permiso en lectura: el detalle omite los internos para callers sin `Incident:CommentInternal`).
- **Given** un Reporter con `is-internal: true`
- **When** `POST comments`
- **Then** `403` (D9).
- **Given** la incidencia en `Closed`
- **When** `POST comments`
- **Then** `409 Incident.InvalidTransition` (D8).
- **Given** body vacío o >5.000
- **When** `POST comments`
- **Then** `400` (FluentValidation).

### US-4: Timeline en el detalle

- **Given** una incidencia con creaciones/transiciones/asignaciones/comentarios
- **When** `GET /api/v1/incidents/{id}` (member con `Incident:View`)
- **Then** `200` con `timeline` (≤50 entradas DESC): `{at, action, actor-email, summary}`; los comentarios internos solo aparecen para callers con `Incident:CommentInternal` (D9 en lectura).
- **Given** el mismo detalle pedido por un Reporter
- **When** `GET`
- **Then** los comentarios internos y sus entradas de timeline **no aparecen** (sin oráculo: el cuerpo es el mismo para "no existe" que para "no visible" en el campo concreto).

## 5. API

ProblemDetails ES/EN, kebab-case, validación FluentValidation, gates heredados (003/004). Detalle de errores por escenario:

| Método y ruta | Auth | Éxito | Errores |
|---|---|---|---|
| `POST /api/v1/incidents/{id}/transition {to}` | `Incident:Transition` | `200` cuerpo actualizado | 400 · 401 · 403 (rol/permiso) · 404 · 409 `InvalidTransition` |
| `POST /api/v1/incidents/{id}/assign {assignee-id \| auto}` | `Incident:Assign` | `200` cuerpo actualizado | 400 · 401 · 403 · 404 · 409 `AlreadyAssigned` · 422 `InvalidAssignee`/`EmptyAgentPool` |
| `POST /api/v1/incidents/{id}/comments {body, is-internal?}` | `Incident:Comment` | `201` + Location | 400 · 401 · 403 (interno sin permiso) · 404 · 409 (D8) |
| `GET /api/v1/incidents/{id}` (extendido) | `Incident:View` | `200` + `assigned-to/assigned-at` + `timeline` | 401 · 403 · 404 |
| `GET /api/v1/incidents` (extendido) | `Incident:View` | `200` + `assigned-to` en items | idem 006 |

Modificaciones no breaking: el detalle/lista ganan campos (`assigned-to`, `assigned-at`, `timeline`); valores `status` ampliados (`in-progress`, `resolved`, `closed` — kebab en API, `Open/InProgress/…` en VO). Swagger/fixture/api-client actualizados (patrón 006: fixture canónico, guardián anti-Pascal).

## 6. Web (frontend-web)

- **Detalle** (`IncidentDetailPage` extendido): botones de acción según estado+rol (`Iniciar trabajo`, `Resolver`, `Cerrar`, `Reabrir` — visibles solo si el caller puede hacer la transición), panel de asignación (manual con selector de Agents/Admin activos + botón round-robin si tiene `Incident:Assign`), sección de comentarios (hilos públicos e internos según permiso, formulario con marca "Interno" solo si `Incident:CommentInternal`), **timeline** renderizado desde el detalle.
- **Lista**: columna `assigned-to` (email) y chip de estado extendido (`incident.status.InProgress/Resolved/Closed` + fallback unknown); acción rápida "Tomar" (assign auto) opcional para Agents — decisión mínima, documenta.
- i18n `incident.*` nuevas claves (transiciones, asignación, comentarios, timeline, errores); tokens D10; a11y AA; api-client regenerado vía fixture canónico (nunca manual).
- Tests Vitest+RTL ≥70%: render de acciones por estado/rol, transiciones exitosas + 409 mapeado, asignación manual/auto + 409/422, comentarios público/interno + visibilidad, timeline render, paridad i18n.

## 7. Mobile (Expo)

- **Detalle** (`app/tickets/[id].tsx` extendido): acciones de transición (mismas reglas por rol), comentarios (público/interno según permiso), timeline read-only.
- **Lista**: chip de estado extendido + `assigned-to`.
- i18n ES/EN; cache propia del feature (patrón 006) con invalidación tras mutaciones; tests Jest con assert anti-XSS (comentarios como texto plano) y mock de router; gates typecheck/lint/i18n-check.

## 8. i18n keys (ES/EN, paridad en CI)

- **Backend** (`IncidentTexts` extiende): `InvalidTransition`, `AlreadyAssigned`, `InvalidAssignee`, `EmptyAgentPool` (+ acciones de auditoría `IncidentStateChanged`, `IncidentAssigned`, `IncidentCommented`).
- **Web/móvil**: `incident.status.*` (InProgress/Resolved/Closed), `incident.transition.*`, `incident.assign.*`, `incident.comment.*`, `incident.timeline.*`, errores por código.

## 9. Tests de aceptación (mínimos)

- **Domain (unit, ≥80%)**: matriz de transiciones (válidas/inválidas, `Closed` terminal), comentarios como hijas vía raíz (bloqueo en `Closed`, `CommentBody`), asignación (`AlreadyAssigned`, `AssigneeId`), eventos con From/To.
- **Application (unit)**: handlers transition/assign/comments con matriz de roles (Reporter/Agent/Admin), round-robin (pool fake, rotación, `EmptyAgentPool`), conflicto de transición paralela (update condicional), errores uniformes; validadores; `TenantId` de `ITenantContext`.
- **Integración (Api, dual-BD)**: flujos US-1…US-4 completos; **matriz de permisos por rol** (Reporter confirma cierre y reabre, no transiciona ni asigna ni comenta interno); round-robin distribuye entre los Agents del pool; comentarios internos **invisibles para Reporter** (lectura y timeline); timeline proyectado; aislamiento A-no-ve-B; 404 uniforme; concurrencia de transiciones en dual-BD.
- **Seguridad negativa**: escalada de rol imposible vía API (matriz en Domain+Application, probada); comentarios internos nunca filtrados a Reporter (tests de fuga); diffs de auditoría sin body de comentarios ni emails.
- **Web (≥70%)** y **móvil (Jest)**: §6/§7 con anti-XSS.

## 10. Auditoría y observabilidad

- Toda mutación (transición/asignación/comentario) por el pipeline de auditoría existente (acciones D10, diff `{from,to}`/`{assigned-to}`/sin body); el timeline es proyección del mismo `AuditLog` (D4 — una sola fuente de verdad); logs Serilog sin PII.
