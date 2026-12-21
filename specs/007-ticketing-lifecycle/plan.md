# Plan 007: Ticketing — Ciclo de vida de la incidencia

> Spec: `specs/007-ticketing-lifecycle/spec.md` · Tareas: `specs/007-ticketing-lifecycle/tasks.md`
> Decisiones D1–D4 aprobadas por el usuario (2026-12-17); D5–D12 ratificadas con la aprobación de la spec.

## 1. Bounded contexts tocados

| Contexto | Impacto |
|---|---|
| **Ticketing** | Máquina de estados en `IncidentStatus`/`Incident`, entidad hija `IncidentComment`, asignación, contador de round-robin, eventos D10, proyección timeline. |
| Identity & Tenancy | Sin cambios de código: permisos `Incident:Assign/Transition/Comment/CommentInternal` ya en catálogo de 003; el pool de Agents y los emails se resuelven por **nuevos puertos de lectura** en Ticketing (proyección sobre Memberships/Users, sin tipos de Identity en Domain/Application). |
| Billing / Notification | Sin tocar (`IQuotaGuard` no aplica; eventos D10 son la semilla para 009). |

## 2. Agregados y reglas (resumen)

- Raíz **`Incident`** (006) gana: `AssignedTo`/`AssignedAt`; comportamiento de transiciones (matriz D5: `Open→InProgress→Resolved→Closed`, `Resolved→Open`; `Closed` terminal) con la matriz de roles D2 como parámetro de Application; `Assign` (D7: `AlreadyAssigned`; D3 pool); `AddComment` (hija `IncidentComment`, D8: bloqueado en `Closed`; D9: interno solo con permiso).
- **`IncidentStatus`** extiende `InProgress/Resolved/Closed` + `CanTransitionTo` fail-closed.
- **`AssignmentCounters`**: contador atómico por `(OrganizationId, CategoryId)` (patrón 006 probado) + `IAgentPoolResolver` (Agents activos ordenados por antigüedad de membership).
- **Eventos**: `IncidentStateChanged` (From/To), `IncidentAssigned`, `IncidentCommented` — semilla de 009.
- **Timeline**: proyección de `AuditLog` (D4) en el detalle (≤50 DESC, actor-email por join; internos filtrados por permiso en lectura).

## 3. Contrato API (no breaking en lo existente)

`POST /api/v1/incidents/{id}/transition {to}` · `POST /{id}/assign {assignee-id|auto}` · `POST /{id}/comments {body, is-internal?}` (201+Location) · `GET /{id}` extendido (+`assigned-to/assigned-at/timeline`) · `GET /incidents` extendido (+`assigned-to` en items). Códigos: 409 `InvalidTransition`/`AlreadyAssigned`, 422 `InvalidAssignee`/`EmptyAgentPool`, 403 por rol/permiso, 404 uniforme. Swagger/fixture/api-client con el patrón de 006 (guardián anti-Pascal, fixture canónico).

## 4. Migración EF (agnóstica)

- **`AddIncidentLifecycle`** (aditiva): `Incidents` + `AssignedTo` (nullable Guid) + `AssignedAt` (DateTimeOffset?); tabla `IncidentComments` (Id, OrganizationId NOT NULL→convención, IncidentId Guid, AuthorId Guid, Body ≤5.000, IsInternal bool, CreatedAt; índices `(OrganizationId, IncidentId, CreatedAt)` y de convención); tabla `AssignmentCounters` (OrganizationId+CategoryId PK compuesta, LastNumber, Version concurrency token).
- Sin FK (integridad lógica, patrón 006); sin backfill (`AssignedTo` NULL, counters vacíos). Tests dual-BD: migración, índices, contador bajo concurrencia.

## 5. i18n

Backend `IncidentTexts` (+4 claves) · web/móvil `incident.*` (estados, transiciones, asignación, comentarios, timeline, errores) — paridad en CI.

## 6. Dependencias nuevas

**Ninguna** (§9: sin cambios; comentarios en texto plano como 006 D2).

## 7. Tests (resumen)

Unit Domain ≥80% (matriz de estados, hijas vía raíz, eventos) · unit Application (matriz de roles, round-robin, conflicto paralelo, errores) · integración Api dual-BD (US-1…US-4, matriz de permisos por rol, internos invisibles a Reporter, timeline, concurrencia) · web Vitest ≥70% · móvil Jest · seguridad negativa (escalada de rol, fuga de internos, diffs sin PII).

## 8. Riesgos y decisiones abiertas

- Conflicto de transición paralela: `UPDATE … WHERE status=@from` verificando filas (patrón probado) → la perdedora recibe `409` determinista.
- Round-robin: contador por categoría solo tiene sentido con categoría resuelta (la incidencia la lleva desde 006); pool estable por antigüedad de membership.
- Timeline desde AuditLog: los diffs internos (`isActive` naming) NO se exponen crudos — la proyección genera `summary` estructurado por acción; sin body de comentarios ni emails en diffs.

## 9. Cobertura de verificación

Criterios AGENTS §11: spec/plan/tasks enlazados · matriz de estados y reglas en Domain, casos de uso en Application, puertos en Infrastructure, endpoints finos · tests verde + aislamiento tenant + dual-BD · OpenAPI + i18n ES/EN + auditoría + ProblemDetails · escenarios OpenSpec satisfechos · api-client regenerado desde fixture canónico.
