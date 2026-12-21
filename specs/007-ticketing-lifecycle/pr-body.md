Closes specs/007-ticketing-lifecycle.

## Resumen

Ciclo de vida de la incidencia (spec 007): máquina de estados D5 (`Open→InProgress→Resolved→Closed` + `Resolved→Open`; `Closed` terminal), matriz de roles D2 en Domain+Application (Reporter confirma cierre y reabre), asignación manual + round-robin por categoría (contador atómico), comentarios públicos/internos (D8/D9 con tests de fuga), timeline = proyección de `AuditLog`, eventos D10 sembrados para 009.

## Alcance

- **Domain**: `IncidentStatus` extensible (4 estados, `CanTransitionTo` fail-closed), `Incident.TransitionTo/Assign/AddComment`, hija `IncidentComment` (solo vía raíz), VO `CommentBody` 1..5.000.
- **Application**: comandos transition/assign/comments + queries extendidas; puertos `IAgentPoolResolver`/`IIncidentTimelineReader`/`IAssignmentCounter`/`IIncidentStatusGuard`; matriz D2 con 403; auditoría sin body.
- **Infrastructure**: migración aditiva `AddIncidentLifecycle` (dual-BD, sin FK), guard `ExecuteUpdate` condicional, contador atómico con read-your-own-writes validado, timeline con summary estructurado (nunca diff crudo).
- **Api**: endpoints transition/assign/comments (201+Location), detalle/lista extendidos, mapping 409/422/403/400 ProblemDetails ES/EN, guardia swagger + fixture canónico, api-clients web+móvil regenerados.
- **Web**: acciones por estado/rol, panel de asignación, comentarios, timeline, chip extendido (558 tests, cobertura feature ≥70%, anti-XSS).
- **Mobile**: transiciones con confirmación inline, comentarios, timeline read-only, caché invalidada (475 tests Jest, anti-XSS).

## Verificación

- **T7 spec↔código**: 5/5 requirements, 12/12 escenarios con prueba (66 ejecuciones dual-BD Postgres+SQL Server, concurrencia real incluida). No critical; 2 warnings triageados (UX de capacidades convergente; asignación manual en UI limitada a Admin) → mejoras v1.1 (`/me` de permisos, endpoint de pool).
- **Bug real corregido en T4**: el guard de estado revertía el agregado en memoria (200 con estado viejo, eventos de dominio con estado viejo) — fix `OriginalValues.SetValues`, probado dual.
- **Hallazgo de proceso registrado**: el Designer de una migración nueva puede salir Npgsql-flavored → validar dual antes de dar por lista.

## Checklist AGENTS §11

- [x] Spec + plan + tasks enlazados (specs/007 + openspec archive 2026-12-21)
- [x] Reglas en Domain, casos de uso en Application, infra tras puertos, endpoints finos
- [x] Tests verde + aislamiento tenant (dual-BD y por endpoint) + concurrencia
- [x] OpenAPI + i18n ES/EN + auditoría + ProblemDetails
- [x] Sin dependencias nuevas (§9); `dotnet format` + ESLint OK
- [x] Escenarios OpenSpec satisfechos; `PENDING_DYNAMIC_TEST` en dispositivo móvil registrado (no PASS)
