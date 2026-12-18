# Roadmap MVP — Fixedfy v1.0

> Refina el §12 del README en specs ejecutables bajo el protocolo SDD de `AGENTS.md`.
> Cada línea de este roadmap se convierte en `specs/NNN-<feature>/spec.md` vía `/spec` antes de tocar código.
> **Numeración reservada**: no crear specs fuera de este orden sin actualizar este documento.

## 1. Definición de MVP terminado (slice demostrable)

Una organización nueva se provisiona; un **Reporter** crea una incidencia con adjuntos desde web y desde móvil; un **Agent** la recibe por email/push, la toma del Kanban, la resuelve dentro de SLA; el Reporter confirma el cierre (o se auto-cierra); un **TenantAdmin** configura categorías/prioridades/SLA, ve MTTR y cumplimiento de SLA, gestiona usuarios con 2FA y exporta sus datos (RGPD). Todo aislado por tenant, auditado y en ES/EN.

**Checklist de salida del MVP** (ver también §6):

- [ ] Las 15 specs en estado VERIFICADA (verificación con `openspec-verify-change`, sin hallazgos bloqueantes).
- [ ] Verificación de seguridad global (auditoría OWASP vía `owasp-security-coordinator`) sin hallazgos críticos/altos abiertos.
- [ ] CI en verde: format, unit, integración dual-BD (Postgres + SQL Server), web/móvil tests, license-check OSS.
- [ ] Coberturas: ≥80% Domain/Application, ≥70% web.
- [ ] `docker compose up` levanta API + Postgres + Mailhog y el quickstart del README funciona tal cual.

## 2. Reglas de ejecución

1. **Una spec = un PR-stream pequeño**: cada spec pasa por `/spec → /plan → /tasks → /implement → verificación (`openspec-verify-change`)`, ejecutando la implementación el área correspondiente (`backend-implementer`, `database-implementer`, `web-implementer` o `mobile-implementer`).
2. **Valor vertical por spec**: se implementa backend → web → móvil dentro de la misma spec antes de pasar a la siguiente (salvo las marcadas "solo backend"), para mantener el producto demostrable siempre.
3. **Fases secuenciales; specs paralelizables** dentro de una fase si no hay dependencia explícita (indicada en cada spec).
4. **Puerta de fase**: al cerrar cada fase, verificación `openspec-verify-change` de todas sus specs + auditoría con `owasp-security-coordinator` con ámbito de fase.
5. Cross-cutting obligatorio en toda spec: i18n ES/EN, auditoría de mutaciones, aislamiento multi-tenant con test, ProblemDetails, OpenAPI actualizado.

## 3. Fases y specs

### Fase 0 — Plataforma base (habilita todo lo demás)

| Spec | Título | Contexto | Tamaño |
|---|---|---|---|
| **001** | `bootstrap-monorepo` | — (plataforma) | L |

- **Objetivo**: esqueleto del monorepo y tuberías: solución .NET 8 (`Domain/Application/Infrastructure/Api`), Vite+React+TS, Expo+Expo Router, `deploy/docker-compose.yml` (Postgres + Mailhog), CI (`ci.yml`: format → build → unit → dual-BD → web/móvil → license-check → docker), Serilog JSON sin PII, `/health/live|ready`, Swagger en `/swagger/v1/swagger.json`, scaffolding i18n (`.resx`, `es.json`/`en.json`, i18next), EF Core agnóstico con proveedor por env y seed dev (`test-tenant`, admin@fixedfy.test).
- **API**: `GET /health/live`, `GET /health/ready`, `GET /`.
- **GWT clave**: Given compose levantado, When pido `/health/ready`, Then responde 200 con checks de BD y storage; Given CI, When hay un PR, Then falla si falta traducción ES/EN o licencia no OSI.
- **Dependencias**: ninguna. **Áreas**: backend + web + móvil (scaffolds) + CI/deploy.

### Fase 1 — Identity & Tenancy (sin esto no hay producto)

| Spec | Título | Contexto | Depende de | Tamaño |
|---|---|---|---|---|
| **002** | `identity-auth` | Identity & Tenancy | 001 | M |
| **003** | `identity-tenancy-rbac` | Identity & Tenancy | 002 | L |
| **004** | `identity-2fa-rgpd` | Identity & Tenancy | 003 | M |

- **002 `identity-auth`**: login/logout, JWT access 15m + refresh rotativo httpOnly 7d, Argon2id, lockout 5 intentos, rate-limit en login. API: `POST /api/v1/auth/login|refresh|logout`. Web: pantalla login + gestión de sesión; móvil: login + `session-store` (SecureStore). GWT: refresh usado dos veces → 401; 5 fallos → lockout temporal.
- **003 `identity-tenancy-rbac`**: aprovisionamiento de `Organization` (slug + admin inicial), `Membership`, roles `TenantAdmin/Agent/Reporter` como **políticas de permiso** (`Incident:Create`, `Incident:Assign`, `Tenant:Configure`…), middleware `X-Tenant-Slug` + claim `tenant_id`, global query filter por `OrganizationId`, **test de aislamiento A-no-ve-B**, gestión de usuarios por Admin (invitar/activar/desactivar/rol). Aquí nace el **interceptor de auditoría** (`AuditLog{tenant, actor, action, entity, diff, at}`) que usará toda mutación posterior. API: `POST /api/v1/organizations`, `GET|POST|PATCH /api/v1/users`.
- **004 `identity-2fa-rgpd`**: 2FA TOTP (obligatorio para `TenantAdmin`, opcional resto) con códigos de recuperación; RGPD: `GET /me/export`, `DELETE /me`, retención configurable. API homónima. GWT: Admin sin 2FA configurado → no puede operar hasta activarlo.

### Fase 2 — Core Ticketing (el corazón)

| Spec | Título | Contexto | Depende de | Tamaño |
|---|---|---|---|---|
| **005** | `ticketing-taxonomy` | Ticketing | 003 | S |
| **006** | `ticketing-create-incident` | Ticketing | 005 | M |
| **007** | `ticketing-lifecycle` | Ticketing | 006 | L |
| **008** | `file-attachments` | File | 006 | M |

- **005 `ticketing-taxonomy`**: categorías y prioridades configurables por tenant (CRUD Admin + defaults semilla). API: `/api/v1/categories`, `/api/v1/priorities`.
- **006 `ticketing-create-incident`**: `Incident` (título, descripción Markdown, categoría, prioridad) con reglas en Domain; evento `IncidentCreated`; hook `IQuotaGuard.AllowCreateTicket` (NoOp si Billing off); lista paginada + detalle. API: `POST|GET /api/v1/incidents`, `GET /api/v1/incidents/{id}`. Web: formulario + lista; móvil: crear + lista (online por ahora). GWT: Reporter crea → 201 + Location y lo ve en su lista; otro tenant → 404.
- **007 `ticketing-lifecycle`**: transiciones ITIL (`Open→InProgress→Resolved→Closed`, `Resolved→Reopened`) con permisos por rol y conflictos `409`; asignación manual + round-robin por categoría; comentarios públicos/internos; timeline de cambios auditable en el detalle. API: `POST /api/v1/incidents/{id}/transition|assign|comments`. Web: acciones en lista/detalle + timeline; móvil: transiciones y comentarios.
- **008 `file-attachments`**: `IFileStorage` con `LocalFileStorage` (dev); subida con validación MIME + tamaño vía `IQuotaGuard.AllowAddAttachment`; descarga por `StorageKey` (nunca ruta física). API: `POST /api/v1/incidents/{id}/attachments`, `GET /api/v1/attachments/{key}`. Web/móvil: adjuntar y previsualizar.

### Fase 3 — Notification + SLA

| Spec | Título | Contexto | Depende de | Tamaño |
|---|---|---|---|---|
| **009** | `notification-core` | Notification | 007 | M |
| **010** | `sla-policies` | Notification | 009 | M |

- **009 `notification-core`**: centro in-app + email SMTP (plantillas i18n en `Infrastructure/Templates/{es,en}`) + push Expo; consumidores de `IncidentCreated/Assigned/Commented/StateChanged`; reintentos con backoff + DLQ; sin PII sensible en push. Web: campana/centro; móvil: registro de token push + centro. Paralelizable con 008.
- **010 `sla-policies`**: `SlaPolicy` por prioridad+categoría (`timeToRespond`/`timeToResolve`, calendario laboral simple), watcher de fondo que emite `SlaAtRisk`/`SlaBreached`, escalado (reasigna a supervisor + notifica). CRUD Admin de políticas. GWT: ticket sin respuesta al vencer `timeToRespond` → escalado + notificación al supervisor.

### Fase 4 — Reporting & Dashboard

| Spec | Título | Contexto | Depende de | Tamaño |
|---|---|---|---|---|
| **011** | `reporting-views` | Reporting | 007 | M |
| **012** | `reporting-metrics` | Reporting | 010 | M |

- **011 `reporting-views`**: read models CQRS: Kanban por estado, lista con filtros (estado, prioridad, categoría, asignado, fechas, texto) y paginación con `X-Total-Count`. Web: tablero Kanban + filtros; móvil: lista filtrada. **Consolida el design system iniciado en 004** (D10: tokens + componentes propios en CSS; sin dependencias de UI).
- **012 `reporting-metrics`**: MTTR, MTBF por categoría, SLA compliance %, backlog por agente. API: `GET /api/v1/reports/...`. Web: panel de métricas con rango de fechas.

### Fase 5 — Móvil offline, Billing opcional y endurecimiento

| Spec | Título | Contexto | Depende de | Tamaño |
|---|---|---|---|---|
| **013** | `mobile-offline` | Ticketing/Notification (cliente) | 007, 009 | M |
| **014** | `billing-quotas` *(opcional)* | Billing | 006 | M |
| **015** | `release-hardening` | — (plataforma) | todas | M |

- **013 `mobile-offline`**: lecturas cacheadas (TanStack Query + SQLite), creaciones/comentarios en cola **outbox** con sync al reconectar e idempotencia; manejo de `409` en conflictos. GWT: crear ticket sin red → aparece al reconectar sin duplicados.
- **014 `billing-quotas`**: `ManualBillingProvider` + edición de `Plan{maxUsers, maxTicketsPerMonth, maxStorageBytes, slaPremium}` por Admin; superación → `403 QuotaExceeded` (problem+json) + evento → aviso al Admin. Con `Billing:Enabled=false` todo esto es invisible (NoOp). **Opcional para declarar MVP cerrado**: el resto funciona sin ella.
- **015 `release-hardening`**: cabeceras `CSP/HSTS/X-Content-Type-Options`, CORS allowlist, `docs/threat-model.md` y `SECURITY.md` actualizados, gates de cobertura en CI, imagen Docker de producción + guía de despliegue, verificación de seguridad del repo completo (auditoría OWASP con `owasp-security-coordinator`) como puerta final.

## 4. Cross-cutting (no son specs, viven en todas)

- Auditoría de toda mutación (interceptor EF / pipeline MediatR) desde 003.
- i18n ES/EN en cada key nueva (CI falla si falta).
- Test de aislamiento multi-tenant en cada caso de uso que lea/escriba datos.
- Tests dual-BD (Postgres + SQL Server) en todo lo que toque EF.
- OpenAPI/Swagger con ejemplos en cada endpoint nuevo.
- Licencias OSI: toda dependencia nueva declarada en el `plan.md` de su spec.

## 5. Fuera del MVP (no crear specs todavía)

SSO/OIDC, SMS/Twilio, chat en vivo, calendarios SLA complejos, IA triage, facturación fiscal/Stripe, rol Auditor, adjuntos presigned S3, bus de eventos externo, multi-región, tablets. (Coincide con README §3.5 y §12: v1.1+.)

### 5.1 Candidatas registradas (v1.1)

- **016 `persistence-uow` — Normalización Repository + UnitOfWork transversal** (propuesta 2026-12-18 por el usuario; ver `specs/016-persistence-uow/CANDIDATE.md`): puerto explícito `IUnitOfWork` (Application → Infrastructure/EF) para commit por caso de uso y transacciones testables; normalizar repos en los 6 bounded contexts. Los repos ya existen; la ganancia es uniformidad/testabilidad, no capacidad. **Ejecutar tras fusionar 007**, alcance incremental (Ticketing primero). Requiere spec propia (§1 SDD) con dual-BD completo.

## 6. Criterios de cierre del MVP

1. Checklist de §1 completo.
2. Las 14 specs obligatorias (001–013 + 015) en VERIFICADA; 014 opcional decidida (incluida o aplazada a v1.1) y anotada aquí.
3. Demo del slice de §1 ejecutada de punta a punta en web y móvil contra Postgres **y** SQL Server.
4. README actualizado si la arquitectura evolucionó; `docs/ubiquitous-language.md` al día.

## 7. Orden de trabajo sugerido (primeras 5 specs)

1. `/spec 001` → aprobar → `/plan 001` → `/tasks 001` → `/implement 001` (scaffolds + CI).
2. `/spec 002` … idem (login usable en web y móvil).
3. `/spec 003` (aquí se juegan el aislamiento y la auditoría: invertir el tiempo de revisión que haga falta).
4. `/spec 004` y `/spec 005` pueden ir en paralelo (áreas/dependencias distintas).
5. `/spec 006`: primer valor de negocio visible; celebrar 🎉.
