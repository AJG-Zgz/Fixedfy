# Design: ticketing-lifecycle (spec 007)

> Espeja `specs/007-ticketing-lifecycle/spec.md` y `plan.md`. Riesgo proporcional: máquina de estados con concurrencia, matriz de roles y visibilidad de comentarios internos — sin secretos ni criptografía.

## 1. Componentes y capas

```
Fixedfy.Domain.Ticketing
  IncidentStatus: + InProgress/Resolved/Closed + CanTransitionTo (fail-closed)
  Incident: StartProgress/Resolve/Close/Reopen/Assign/AddComment (hija IncidentComment solo vía raíz)
  Reglas: matriz D5 (estados), matriz D2 (roles como parámetro de Application), D7/D8/D9
  Events: IncidentStateChanged(From/To), IncidentAssigned, IncidentCommented
Fixedfy.Application.Ticketing
  Commands: TransitionIncident, AssignIncident, AddIncidentComment
  Queries: GetIncident (+timeline), ListIncidents (+assigned-to)
  Ports: IAgentPoolResolver (Agents activos por antigüedad), IIncidentTimelineReader (proyección AuditLog)
  Concurrencia: UPDATE … WHERE status=@from verificando filas → perdedora 409
Fixedfy.Infrastructure
  IncidentCommentConfiguration, AssignmentCounterConfiguration (contador atómico por (org,categoryId), patrón 006),
  EfAgentPoolResolver, EfIncidentTimelineReader, EfAssignmentCounter, Migración AddIncidentLifecycle
Fixedfy.Api
  Endpoints: transition/assign/comments + detalle extendido · IncidentTexts +4 · guardián swagger
frontend-web features/incidents · mobile features/ticketing + pantallas
```

## 2. Contrato y flujos de datos

- Transición: endpoint (policy `Incident:Transition`) → validador → handler: carga incidente (tenant del `ITenantContext`), aplica matriz de roles D2 (el rol efectivo lo aporta el snapshot de membership de 003; Domain recibe `canConfirmClose/canReopen`), `Incident.StartProgress/…` (valida D5), persiste con update condicional por estado previo → conflicto paralelo → `409` determinista. Auditoría `IncidentStateChanged` con diff `{from,to}`.
- Asignación: policy `Incident:Assign` → manual (`assignee-id` validado contra pool extendido Agent/Admin activo del tenant → `422 InvalidAssignee` uniforme) o `auto` (contador `(org, categoryId)` → pool de Agents → `EmptyAgentPool` si vacío) → `AlreadyAssigned` si `AssignedTo` no null → persistencia atómica. Auditoría `IncidentAssigned`.
- Comentarios: policy `Incident:Comment` (+ `Incident:CommentInternal` para `is-internal` → si no, `403`), D8 en `Closed` → `409`; hija vía raíz; auditoría sin body. Lectura: el detalle omite internos para callers sin el permiso (y del timeline).
- Timeline (D4): proyección de `AuditLog` (entity=Incident, entityId) ≤50 DESC con `summary` estructurado por acción (nunca diff crudo) y actor-email por join tenant-scoped.

## 3. Límites de confianza y aislamiento

- Aislamiento: filtro global + parámetro de tenant en todas las lecturas/escrituras; `404` uniforme en mutation endpoints.
- Matriz de roles **en Domain+Application**: la UI solo condiciona render; jamás autoriza (§3/§13). Escalada imposible vía API — probada por tests negativos por rol.
- Internos: filtrado por permiso **en lectura** (detalle y timeline); tests de fuga obligatorios (Reporter no ve contenido ni presencia).
- PII: actor-email solo en proyección de lectura; diffs sin body ni emails (§3).

## 4. Persistencia y esquema

- `Incidents` + `AssignedTo` (nullable) + `AssignedAt`; `IncidentComments` (OrganizationId → convención de tenant, IncidentId, AuthorId, Body ≤5.000, IsInternal, CreatedAt; índice `(OrganizationId, IncidentId, CreatedAt)`); `AssignmentCounters` (PK compuesta (OrganizationId, CategoryId), LastNumber, Version concurrency token — patrón 006).
- Sin FK (integridad lógica); sin backfill; migración agnóstica dual-BD.

## 5. Threat modeling proporcional

| Amenaza | Control | Evidencia |
|---|---|---|
| Transición paralela → estado corrupto | Update condicional por estado previo + 409 perdedora | Test de concurrencia dual-BD |
| Escalada de rol (Reporter transiciona/asigna) | Matriz D2 en Domain+Application + policies | Tests negativos por rol |
| Fuga de comentarios internos a Reporter | Filtrado por permiso en lectura (detalle+timeline) | Tests de fuga |
| Round-robin roto por carrera | Contador atómico `(org, categoryId)` + concurrency token | Test dual-BD |
| XSS vía comentarios | Texto plano (patrón 006 D2) + assert anti-XSS web/móvil | Tests estáticos |
| Auditoría manipulable / diffs con PII | Pipeline existente 003; diff sin body/emails; timeline como proyección de solo lectura | Scan de diffs |

ASVS 5.0.0 L2: autorización por permiso por petición, matriz de estados fail-closed, validación de entradas, errores sin oráculo, auditoría íntegra. IDs contrastados en auditoría de fase.

## 6. Decisiones registradas

- D1–D4 aprobadas por el usuario (2026-12-17): reapertura = transición a `Open`; Reporter confirma cierre y reabre; pool solo Agents; timeline = proyección de AuditLog.
- D5–D12 del orquestador (ratificables): `Closed` terminal; auto-cierre fuera (010/v1.1); `AlreadyAssigned` sin reasignación; comentarios bloqueados en `Closed`; `is-internal` sin permiso → `403`; eventos D10 para 009.
- Round-robin con orden de pool por antigüedad de membership (determinista); contador por categoría (la incidencia ya la lleva).
- Timeline genera `summary` estructurado (nunca diff crudo) — los diffs internos de auditoría no son contrato de UI.

## 7. Riesgos residuales y observabilidad

- Residuales: ninguno crítico abierto; reasignación/desasignación y edición de comentarios registrados como mejoras v1.1.
- Observabilidad: auditoría íntegra de mutaciones; eventos D10 listos para 009; logs Serilog sin PII.

## 8. Estrategia de pruebas

Domain unit ≥80% (matriz de estados/roles, hijas, eventos) · Application unit (matriz, round-robin, conflicto paralelo, errores) · Api dual-BD (US-1…US-4, matriz de permisos, fuga de internos, timeline, concurrencia) · web ≥70% · móvil Jest · seguridad negativa. Referencias: spec §9; tasks T1–T8.
