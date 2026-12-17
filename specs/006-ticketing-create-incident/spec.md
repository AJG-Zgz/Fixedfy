# Spec 006: Ticketing — Creación de incidencias (`Incident`)

> **Estado**: APROBADA (2026-12-16, por el usuario; D1–D4 aprobadas en la misma sesión, D5–D8 ratificadas con la aprobación).
> **Rama prevista**: `feat/specs-006-ticketing-create-incident` · PR pequeño con `Closes specs/006`.
> **Referencia**: `docs/roadmap-mvp.md` Fase 2. Depende de: 003 (identity/tenancy/rbac) y **005 (ticketing-taxonomy, fusionada 2026-12-16)**.
> **Áreas**: backend (contexto Ticketing existente: Domain/Application/Infrastructure/Api) + frontend-web (formulario + lista + detalle) + mobile (crear + lista + detalle, online).
> **Tamaño**: M.

## 1. Contexto

- **Bounded context**: `Ticketing` (segunda spec; los proyectos `Fixedfy.Domain.Ticketing`/`Fixedfy.Application.Ticketing` ya existen).
- **Problema / motivación**: primer valor de negocio visible. Un `Reporter` (o Agent/Admin) crea una incidencia con título, descripción Markdown, categoría y prioridad de la taxonomía de su tenant (005); el evento `IncidentCreated` queda sembrado para los consumidores de 009 (Notification); el hook `IQuotaGuard.AllowCreateTicket` queda conectado (NoOp con `Billing:Enabled=false`, facturable en 014). La lista paginada y el detalle preparan el Kanban de 011 y el ciclo de vida de 007.
- **Decisiones aprobadas por el usuario (2026-12-16)**:
  - **D1 — Referencia humana por tenant**: cada incidente lleva `Reference` única por organización en formato `INC-NNNNNN` (contador secuencial **sin reset anual**, ≥6 dígitos con crecimiento natural), generada en Domain desde un contador por tenant con **`UPDATE` atómico en BD** (sin carreras; índice único `(OrganizationId, Reference)`).
  - **D2 — Markdown seguro en 006**: la descripción se **almacena como Markdown** (validación de forma ≤10.000) y en 006 se **muestra como texto plano seguro** (sin HTML, sin `dangerouslySetInnerHTML`, cero superficie XSS). El render Markdown real (marked+DOMPurify con license-check §9) se decide en 011 y queda registrado como deuda de presentación.
  - **D3 — Board compartido del tenant**: todos los members activos (Reporter, Agent, TenantAdmin) ven **todas** las incidencias del tenant (cada entrada lleva `created-by`); la restricción de visibilidad por rol no existe en 006 (007/011 la refinan si hacen falta).
  - **D4 — Móvil crear + lista + detalle**: pantallas móviles de creación, lista y detalle básico (online, sin outbox — eso es 013).
- **Decisiones del orquestador (a ratificar con la aprobación)**:
  - **D5 — Estado único `Open`**: `IncidentStatus` nace con el valor `Open` (VO extensible en 007); sin asignación en creación (`assigned-to` llega en 007; el campo no existe aún).
  - **D6 — Categoría/prioridad válidas y activas**: la creación exige `CategoryId` y `PriorityId` **activos del propio tenant**; inexistente, de otro tenant o inactiva → `422 InvalidCategory` / `422 InvalidPriority` (misma respuesta sin oráculo cross-tenant). Los nombres de taxonomía se resuelven **por join en lectura** (renombrar una entrada actualiza las listas; snapshot congelado no — decisión documentada para 007/011).
  - **D7 — Detalle web read-only**: además de formulario + lista (literal del roadmap), una página de detalle read-only en web (la API ya la da y el flujo de demo la necesita); acciones/timeline llegan con 007.
  - **D8 — `created-by-email` visible dentro del tenant**: lista y detalle incluyen `created-by` (UserId) y `created-by-email` resuelto por join (datos internos del tenant, sin PII fuera de él).
- **Deuda de 005 que se cierra aquí** (deferred H-03/H-05a/H-05b): reconciliación de fixtures web/móvil del swagger y **operationIds camel de 002–004 en el documento vivo** (tarea T8).
- **Fuera de alcance**: transiciones/asignación/comentarios (007), adjuntos (008), notificaciones de `IncidentCreated` (009), filtros avanzados/Kanban (011), offline móvil (013), cuotas reales de billing (014 — 006 solo conecta `IQuotaGuard` con su NoOp), edición/borrado de incidencias (fuera del MVP), render Markdown rico (011).

## 2. Actores y permisos

| Actor | Alcance en esta spec |
|---|---|
| **Reporter / Agent / TenantAdmin** (members activos) | Crear incidencias (`Incident:Create`, catálogo 003 sin cambios); ver lista y detalle del tenant (`Incident:View`); ambos gates heredados aplican (`PasswordChangeRequired`, `TwoFactorRequired`). |
| **IQuotaGuard** | `AllowCreateTicket(tenantId)` se evalúa antes de crear; `Billing:Enabled=false` → `NoOpQuotaGuard` siempre permite; superación → `403 QuotaExceeded` (mapeo existente de 001, verificado). |
| **Anónimo / sin membership / otro tenant** | `401` / `403` / `404` según el patrón de 003–005 (sin oráculo cross-tenant). |

Autorización por políticas de permiso resueltas en BD por petición (003); el tenant se deriva **siempre** del JWT (`ITenantContext`); el actor, del claim `sub` (solo auditoría).

## 3. Modelo de dominio

- **`Incident`** (raíz, `Fixedfy.Domain.Ticketing`): `Id` (VO `IncidentId`), `OrganizationId`, `Reference` (VO `Reference`: `INC-NNNNNN`, normalizada a mayúsculas, única por tenant), `Title` (VO `IncidentTitle`: 1..150, trim), `DescriptionMarkdown` (VO `IncidentDescription`: 1..10.000, Markdown sin validación de sintaxis — es contenido libre), `CategoryId` (VO `CategoryId` de 005), `PriorityId` (VO `PriorityId` de 005), `Status` (VO `IncidentStatus`: `Open`), `CreatedBy` (VO `UserId` de Identity **solo como identificador opaco** — Domain no referencia Identity: VO propio `ActorId` con Guid, decisión T1 de 005 replicada), `CreatedAt`, `UpdatedAt?`.
- **Fábrica**: `Incident.Create(organizationId, reference, title, descriptionMarkdown, categoryId, priorityId, actorId, clock)` → `Result<Incident>`; emite **`IncidentCreated`** (payload: ids, título, categoría, prioridad, actor, timestamp — sin PII más allá del id del actor).
- **Comportamientos en 006**: solo creación (sin mutación de estado — 007 añade transiciones).
- **Contador de referencia**: entidad `ReferenceCounter` (por `OrganizationId`, `LastNumber`); Domain expone `Reference.Next(counterValue)` que valida formato/rango; **el incremento atómico** (fila de contador con `UPDATE … SET LastNumber = LastNumber + 1` y lectura del valor resultante) es responsabilidad de Infrastructure/repositorio (patrón de concurrencia probado en 003/004); el índice único `(OrganizationId, Reference)` es la defensa final (carrera → reintento transparente en Application, máx. 3 reintentos con nueva lectura del contador).
- **Reglas de dominio (síntesis)**:
  1. El estado inicial de toda incidencia es `Open`; no existen otros estados ni transiciones en 006 (VO extensible en 007).
  2. `Reference` es única por tenant e irrepetible (índice único + contador atómico).
  3. La categoría y la prioridad referenciadas deben existir, estar **activas** y pertenecer al tenant (validación en Application contra los repos de 005; el Domain solo exige ids no vacíos).
  4. Toda creación evalúa `IQuotaGuard.AllowCreateTicket` **antes** de tocar el contador (sin consumo de cuota si falla la validación de taxonomía).
- **Prohibiciones**: sin `DbContext` en Api/Application; sin SQL específico de motor en Domain/Application; Ticketing no conoce Identity/Billing (`ActorId` opaco; `IQuotaGuard` es puerto de Application); sin secretos ni PII en logs/diffs.

## 4. Historias de usuario (Given/When/Then)

### US-1: Crear incidencia (Reporter, web o móvil)

- **Given** un Reporter autenticado con membership activa y `Incident:Create`
- **When** `POST /api/v1/incidents {title, description, category-id, priority-id}`
- **Then** `201 Created` + `Location: /api/v1/incidents/{id}` con el cuerpo completo: `{id, reference: "INC-000001", title, description, status: "open", category-id, category-name, priority-id, priority-name, created-by, created-by-email, created-at}`; auditado `IncidentCreated` con diff; `ReferenceCounter` incrementado; evento `IncidentCreated` emitido.
- **Given** el mismo tenant con `Billing:Enabled=true` y cuota mensual agotada
- **When** `POST /api/v1/incidents`
- **Then** `403` problem+json `{code: "QuotaExceeded"}` (sin consumir contador ni crear nada; el evento de dominio de cuota lo consume Notification en 014/009).
- **Given** una `category-id` inexistente, **de otro tenant** o **inactiva**
- **When** `POST`
- **Then** `422 InvalidCategory` (respuesta idéntica en los tres casos, sin oráculo); `422 InvalidPriority` análogo para prioridades.
- **Given** título vacío/>150 o descripción vacía/>10.000
- **When** `POST`
- **Then** `400` (validación FluentValidation) con ProblemDetails ES/EN por campo.
- **Given** carrera de dos creaciones paralelas sobre un tenant sin contador inicializado
- **When** ambas resuelven
- **Then** exactamente **2** incidencias con referencias **consecutivas** (`INC-000001`, `INC-000002`), sin duplicados (contador atómico + índice único como defensa final; test de concurrencia dual-BD).

### US-2: Lista paginada del tenant (board compartido)

- **Given** un member activo del tenant (Reporter incluido, D3)
- **When** `GET /api/v1/incidents?page=1&pageSize=20`
- **Then** `200` con `{items: [...], page, page-size}` y **cabecera `X-Total-Count`** con el total del tenant; orden `created-at` descendente (más nuevas primero); cada item con `{id, reference, title, status, category-id, category-name, priority-id, priority-name, created-by, created-by-email, created-at}` (descripción **excluida** de la lista — solo en detalle).
- **Given** `page=0`, `pageSize=0`, `pageSize>100`
- **When** `GET`
- **Then** `400` (límites: página ≥1, pageSize 1..100, defaults 1/20).
- **Given** un member del tenant B
- **When** `GET /api/v1/incidents`
- **Then** **jamás** aparecen incidencias del tenant A (filtro global + repos; test de aislamiento obligatorio).

### US-3: Detalle

- **Given** una incidencia del tenant y un member activo
- **When** `GET /api/v1/incidents/{id}`
- **Then** `200` con el cuerpo completo (incluida `description`); mismo enriquecimiento de taxonomía por join que la lista.
- **Given** un id inexistente **o de otro tenant**
- **When** `GET`
- **Then** `404 IncidentNotFound` **idéntico** en ambos casos (sin oráculo; test de aislamiento obligatorio).

## 5. API

Todos con ProblemDetails RFC7807 localizado ES/EN, kebab-case JSON, validación FluentValidation, gates heredados de 003/004:

| Método y ruta | Auth | Éxito | Errores |
|---|---|---|---|
| `POST /api/v1/incidents` | `Incident:Create` | `201` + `Location` | 400 · 401 · 403 (sin permiso / `QuotaExceeded`) · 422 `InvalidCategory`/`InvalidPriority` |
| `GET /api/v1/incidents?page&pageSize` | `Incident:View` | `200` + `X-Total-Count` | 400 (paginación) · 401 · 403 |
| `GET /api/v1/incidents/{id}` | `Incident:View` | `200` | 401 · 403 · 404 `IncidentNotFound` |

Notas de contrato:
- `X-Total-Count` en la lista (convención del roadmap §4); paginación `?page&pageSize` kebab-case.
- `Incident:Create` y `Incident:View` ya existen en el catálogo de 003 (Reporters: Create+View; Agents: Create+View+…; Admin: todo) — **sin permisos nuevos**.
- Swagger con ejemplos (patrón de 005 con naming kebab ya corregido); operationIds camel (`listIncidents`, `createIncident`, `getIncident`); regeneración de api-client web **y** móvil desde el fixture reconciliado (T8 cierra la deuda H-03/H-05a/b).

## 6. Web (frontend-web)

- **Feature** `features/incidents/` (api, hooks, components, pages): formulario de creación (title, description textarea, selectores de categoría/prioridad **solo entradas activas** de 005 con React Query), lista paginada (React Query keys `['incidents', sessionId, page]`), y **detalle read-only** (D7) con descripción como texto plano seguro (D2: sin HTML).
- Navegación desde el nav principal (entrada "Incidencias"); roles no-admin acceden igual (Reporter/Agent tienen Create+View).
- i18n `incident.*` ES/EN; a11y AA; api-client generado (nunca `fetch`/`any`); estilos con tokens D10.
- Tests Vitest+RTL (≥70% del feature): render lista, crear exitoso → toast + refresco, errores 409-equivalentes (422/403/400) mapeados a `t()`, paginación, paridad i18n.

## 7. Mobile (Expo)

- **Feature** `features/ticketing/` (crear + lista + detalle, **online**, D4): pantallas en `app/(tabs)/tickets.tsx` (lista) + `app/tickets/[id].tsx` (detalle) + crear (modal o pantalla); `api-client` móvil regenerado desde el fixture reconciliado; `session-store` intacto (sin secretos nuevos); descripción en texto plano seguro (sin HTML webview).
- i18n `incident.*` ES/EN en `src/i18n/`; tests Jest (lógica de feature + pantallas) ≥ cobertura del patrón existente; navegación tipada de Expo Router.
- Fuera: outbox/sync offline (013), push (009).

## 8. i18n keys (ES/EN, paridad en CI)

- **Backend** (`IncidentTexts`): `InvalidCategory`, `InvalidPriority`, `IncidentNotFound` (+ acción de auditoría `IncidentCreated`; reuso `QuotaExceeded` existente).
- **Web**: `incident.*` (lista, formulario, detalle, errores por código).
- **Mobile**: `incident.*` (crear, lista, detalle, errores).

## 9. Tests de aceptación (mínimos)

- **Domain (unit, ≥80%)**: `Incident.Create` (invariantes de VOs, evento exacto, estado `Open`), `Reference.Next` (formato/rango), sin mutaciones de estado.
- **Application (unit)**: `CreateIncident` (éxito, `InvalidCategory/InvalidPriority` uniformes sin oráculo, reintentos de contador ante conflicto simulado, orden de guardas: validación de forma → taxonomía → cuota → contador), `ListIncidents` (paginación, orden, total), `GetIncident` (404 uniforme); validadores; `TenantId` de `ITenantContext`; sin DbContext en Application.
- **Integración (Api, dual-BD)**: flujo US-1…US-3 completo; **contador atómico bajo concurrencia** (creaciones paralelas → referencias consecutivas sin duplicados, en ambos motores); `X-Total-Count` correcto; `QuotaExceeded` con provider que deniega (test del hook real); aislamiento A-no-ve-B (lista y 404); permisos 403; gates heredados; regeneración de api-client web/móvil desde fixture reconciliado.
- **Seguridad negativa**: 401/403/404 según patrón; `category-id` de otro tenant → 422 sin oráculo; descripción Markdown maliciosa **no se ejecuta nunca** (texto plano; sin `innerHTML` en web/móvil — test anti-XSS estático); diffs de auditoría sin PII.
- **Web (Vitest+RTL ≥70%)**: §6. **Mobile (Jest)**: pantallas y navegación de §7.
