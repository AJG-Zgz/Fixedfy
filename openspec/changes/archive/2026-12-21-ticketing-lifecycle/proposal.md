# Propuesta: ticketing-lifecycle (spec 007)

## Por qué

El slice del MVP exige que las incidencias se muevan: el Agent las toma del tablero, las trabaja y las resuelve; el Reporter confirma el cierre o las reabre; la conversación (pública/interna) y el historial hacen el producto usable. El roadmap Fase 2 define 007 como transiciones ITIL con conflictos 409, asignación manual + round-robin por categoría, comentarios públicos/internos y timeline auditable en el detalle. Depende de 003 (permisos ya en catálogo), 005 (taxonomía para el round-robin por categoría) y 006 (`Incident` con `IncidentStatus` extensible y contador atómico probado).

## Qué cambia

- **Máquina de estados** (D1/D5): `Open→InProgress→Resolved→Closed`, `Resolved→Open` (reapertura, sin estado `Reopened`); `Closed` terminal; transición inválida → `409 Incident.InvalidTransition`; conflicto paralelo → 409 determinista (update condicional por estado).
- **Matriz de roles en Domain** (D2): Agent/Admin todas las transiciones; Reporter solo confirma cierre (`Resolved→Closed`) y reabre (`Resolved→Open`).
- **Asignación** (D3/D7): manual (a Agent/Admin activo del tenant, self-assignment permitido) o auto (`round-robin` por contador `(org, categoryId)` sobre el pool de Agents activos); ya asignada → `409 AlreadyAssigned`; sin desasignación en MVP.
- **Comentarios** (D8/D9): públicos (todos los members) e internos (solo Agent/Admin con `Incident:CommentInternal`, invisibles a Reporter en lectura y timeline); bloqueados en `Closed`.
- **Timeline** (D4): proyección de `AuditLog` en `GET /{id}` (≤50 DESC, actor-email, internos filtrados por permiso) — sin tabla nueva ni doble escritura.
- **Eventos D10** (`IncidentStateChanged/Assigned/Commented`) sembrados para 009.
- **Web**: acciones por estado/rol, panel de asignación, comentarios, timeline, chip extendido + `assigned-to`. **Móvil**: transiciones, comentarios y timeline read-only.
- **Migración aditiva** `AddIncidentLifecycle` (`Incidents.AssignedTo/AssignedAt`, `IncidentComments`, `AssignmentCounters`) dual-BD.

## Alcance y fuera de alcance

Actores: members activos con los permisos existentes de 003. Sin PII nueva (emails solo en proyección de lectura). Fuera: notificaciones (009), SLA/auto-cierre (010), Kanban (011), adjuntos (008), offline (013), edición/borrado de comentarios, desasignación/reasignación, render Markdown de comentarios.

## Componentes afectados

`backend/src/Fixedfy.Domain.Ticketing` · `backend/src/Fixedfy.Application.Ticketing` · `backend/src/Fixedfy.Infrastructure/Persistence` + Migrations · `backend/src/Fixedfy.Api` · `frontend-web/src/features/incidents` · `mobile/src/features/ticketing` + pantallas · api-client vía fixture canónico · sin cambios en Identity/Billing ni artefactos protegidos.

## Riesgos principales (proporcionados)

- Transiciones paralelas → `UPDATE … WHERE status=@from` verificando filas (patrón probado 004/006) + 409 determinista; test de concurrencia dual-BD.
- Escalada de rol vía API → matriz de roles en Domain+Application (no en Ui/claims); tests negativos por rol.
- Fuga de comentarios internos a Reporter → filtrado por permiso en lectura del detalle/timeline; tests de fuga.
- Round-robin → contador atómico por categoría (patrón 006); pool estable; `EmptyAgentPool` explícito.
- XSS → comentarios en texto plano (patrón 006 D2) con assert anti-XSS en web y móvil.

Seguridad: ASVS 5.0.0 L2 aplicable (autorización por permiso contra BD, matriz de estados fail-closed, validación de entradas, errores sin oráculo, auditoría sin PII). IDs exactos contrastados en la auditoría de fase; no se inventan en deltas.

## Compatibilidad y despliegue

Aditivo: estados nuevos (el VO está diseñado para extenderse), campos nuevos en respuestas (no breaking), tablas nuevas. Migración sin backfill. Sin dependencias nuevas. Reversión: revert del PR.
