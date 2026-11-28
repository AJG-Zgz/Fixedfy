# AGENTS.md — Reglas obligatorias para agentes (humanos e IA) en Fixedfy

Fuente de verdad: `README.md` + `specs/*/spec.md`. Si hay conflicto, prevalece la spec aprobada. Stack fijo: **.NET 8 Clean/DDD + EF agnóstico (SQL Server/PostgreSQL), React+TS web, Expo móvil, REST+JWT+OpenAPI**. 100% OSS, Apache-2.0.

## 1. Protocolo SDD (bloqueante)

1. Nunca codifiques sin `specs/NNN-<feature>/spec.md` aprobada (qué, actores, criterios Given/When/Then).
2. Luego crea `plan.md` (bounded contexts tocados, agregados, contrato API, migraciones, i18n, tests).
3. Luego `tasks.md` (lista TDD numerada T1..Tn). Marca `[x]` solo con test en verde.
4. Implementa por tareas, PR pequeño con `Closes specs/NNN`.
5. Sin spec → responde con la spec propuesta, no con código.

Estructura spec mínima:

```markdown
# Spec NNN: <título>
- Contexto: Ticketing | Identity | Notification | File | Reporting | Billing
- User stories + GWT
- API: POST /api/v1/... (request/response/errores)
- Reglas dominio + cuotas billing
- i18n keys ES/EN
- Tests aceptación
```

## 2. DDD + Clean + SOLID (no negociable)

- Capas: `Domain (sin deps) → Application (puertos + casos uso + MediatR) → Infrastructure (EF, SMTP, Storage, Billing) → Api (controllers finos)`.
- Un agregado por transacción. Raíces: `Incident, Organization, User, SlaPolicy, Plan/Subscription`. Entidades hijas solo vía raíz. Value Objects inmutables (`TicketId, IncidentStatus, StorageKey`).
- Usa Domain Events: `IncidentCreated/Resolved, QuotaExceeded, SubscriptionExpired`. Ticketing **jamás** referencia a Billing; solo `IQuotaGuard` + eventos.
- SOLID: DIP con `IIncidentRepository, IFileStorage, IBillingProvider, IEmailSender, IPushSender`. SRP: controller valida + llama handler, nada de lógica. OCP: nuevo proveedor storage/billing = nueva clase, no `if provider==`.
- Prohibido: `DbContext` en Api/Application, SQL crudo específico de motor en Domain/Application, `HttpClient` directo en componentes React (usa `api-client` generado desde OpenAPI), lógica de tenant fuera de filtros globales + repos.

Bounded Contexts permitidos: `Ticketing, Identity & Tenancy, Notification, File, Reporting, Billing`. Nuevo contexto solo con actualización de README + lenguaje ubicuo.

## 3. Multi-tenant + Seguridad (prioridad)

- Todo query filtra por `OrganizationId` (global query filter EF + `ITenantContext` desde JWT `tenant_id` + `X-Tenant-Slug`). Test de aislamiento obligatorio (tenant A no ve B).
- Auth: JWT access 15m + refresh rotativo httpOnly 7d, Argon2id, lockout 5 intentos, rate-limit login, 2FA TOTP (obligatorio Admin). Autorización por permisos (`[Authorize(Policy="Incident:Assign")]`), nunca solo por rol string.
- Auditoría: `AuditLog{tenant, actor, action, entity, diff, at}` en toda mutación vía interceptor EF / pipeline MediatR.
- PII: no loguear email/contenido sensible, cifrado TLS, secretos solo env/KeyVault, RGPD: endpoints `GET /me/export`, `DELETE /me` + retención configurable.
- OWASP: valida todo input con FluentValidation (backend) + zod (front), output encoding, CORS allowlist, headers `CSP/HSTS/X-Content-Type`.

## 4. Backend .NET reglas

- `net8.0`, nullable + implicit usings + warnings-as-errors. `dotnet format` limpio.
- EF Core agnóstico: entidades + `IEntityTypeConfiguration`, migraciones genéricas. Nada de `FOR SYSTEM_TIME`, `ILIKE`, `TOP`, hints específicos. Fecha siempre `DateTimeOffset.UtcNow` vía `IDateTimeProvider` (testeable). Dinero con `decimal + Currency VO`.
- API REST: `/api/v1/incidents`, kebab-case JSON, RFC7807 `ProblemDetails`, códigos: `201 Created + Location`, `400 validation`, `401/403 (incl. QuotaExceeded)`, `404`, `409 conflicto estado`, `422 regla dominio`. Versionado por URL, paginación `?page&pageSize` + `X-Total-Count`.
- Contratos: actualiza `Swashbuckle` + ejemplo. Cambio breaking → `/v2` + deprecación.
- Tests: xUnit + FluentAssertions + Testcontainers. Cobertura ≥80% Domain/Application. Cada caso uso: unit (regla) + integración dual-BD (Postgres + SQL Server en CI). Nombres `Method_Scenario_Expected`.

Ejemplo handler correcto:

```csharp
// Application/Ticketing/ResolveIncident.cs
public record ResolveIncidentCommand(Guid TenantId, Guid IncidentId, Guid ActorId) : IRequest<Result>;
public class Handler(IIncidentRepository repo, IQuotaGuard guard, IMediator mediator) : IRequestHandler<...>
{
  public async Task<Result> Handle(...) {
    var incident = await repo.GetAsync(...);
    if (incident is null) return Result.NotFound();
    var r = incident.Resolve(); // regla vive en Domain
    if (r.IsFailed) return r;
    await repo.SaveAsync(incident);
    await mediator.Publish(new IncidentResolved(...));
    return Result.Ok();
  }
}
```

## 5. Frontend web (React+TS) y móvil (Expo)

- Web: `features/<context>/` (components, hooks, api), cliente generado `openapi-typescript + openapi-fetch` desde `/swagger/v1/swagger.json`. Estado server con React Query (keys `['incidents', tenant, filters]`), estado UI con Zustand. Formularios `react-hook-form+zod`. i18n `i18next` ES+EN obligatorio.
- Móvil: Expo Router (`app/(tabs)/tickets/[id].tsx`), misma capa `api-client`, offline-first: lectura cacheada (TanStack Query persist + SQLite), creación en cola `outbox` con sync al reconectar. Push via `expo-notifications`, nunca secretos en bundle.
- Prohibido: `fetch` suelto, `any`, strings user-facing sin `t()`, estilos inline masivos, acceso directo a `SecureStore` fuera de `session-store`.
- Tests: Vitest+RTL (web, ≥70%), Jest+Detox/Maestro (móvil). A11y: labels, contraste, focus.

## 6. Billing configurable

- `Billing:Enabled=false` → `NoOpQuotaGuard` siempre permite, sin tablas billing requeridas.
- `Enabled=true` → `IBillingProvider`: `MockBillingProvider` (dev/test), `ManualBillingProvider` (Admin activa por transferencia), `StripeBillingProvider` (roadmap, no implementar sin spec).
- Límites por `Plan{maxUsers, maxTicketsPerMonth, maxStorageBytes, slaPremium}` editables por Admin. Exceder → `403 application/problem+json {code: QuotaExceeded}` + evento → Notification.
- Ticketing no conoce planes; solo `IQuotaGuard.AllowCreateTicket(tenant) / AllowAddAttachment(tenant, bytes)`.

## 7. Storage, mails y notificaciones

- Solo vía `IFileStorage.SaveAsync(stream, mime)` → devuelve `StorageKey`. Providers: `LocalFileStorage`, `S3CompatibleStorage`, `AzureBlobStorage`. Valida MIME + tamaño + antivirus hook (ClamAV futuro). Nunca ruta física en API.
- Mails (`IEmailSender`: Smtp/SendGrid) + push (`IPushSender`: Expo) con plantillas i18n en `Infrastructure/Templates/{es,en}/`. Reintentos con backoff + DLQ. No enviar PII sensible en push.

## 8. i18n, datos y migraciones

- Nueva key → `es.json` + `en.json` (web/móvil) y `.resx` / `IStringLocalizer` (backend). CI falla si falta traducción.
- Migración EF por cambio modelo + test dual-BD. Seed solo dev (`test-tenant`, admin@fixedfy.test / Admin123!). Nada de `EnsureCreated` en prod.

## 9. Política 100% Open Source

Permitidas solo licencias OSI: `MIT, Apache-2.0, BSD-2/3-Clause, ISC, LGPL-2.1/3.0 (solo como librería, sin modificar), EPL, MPL`. Prohibidas: propietarias, `UNLICENSED`, trial, con telemetría cerrada no desactivable, AGPL en backend vinculado (requiere aprobación explícita por copyleft SaaS).

Antes de añadir dependencia:

1. Declárala en `plan.md` (nombre, versión, licencia SPDX, por qué no hay alternativa OSS).
2. CI `license-check` (`dotnet-project-licenses` + `npm license-checker`) debe pasar.
3. Atribución en `THIRD-PARTY-NOTICES.md` si exige la licencia.

## 10. Git, CI y calidad

- Monorepo `backend/ frontend-web/ mobile/ specs/ docs/ deploy/`. Rama `feat/specs-NNN-short`, Conventional Commits (`feat(ticketing): allow reopen`), PR ≤400 líneas, link spec, checklist: tests dual-BD, swagger actualizado, i18n ES+EN, license-check, audit log.
- CI orden: `format → build → unit → integration (postgres+sqlserver) → web/movil test → license-check → sonar → docker build`. Main protegido, merge solo en verde.
- Logs con Serilog JSON (`traceId, tenantId, userId`), sin PII. Health `/health/live|ready` con checks BD + storage.

## 11. Definición de Done

- [ ] Spec + plan + tasks aprobados y enlazados
- [ ] Regla en Domain, caso uso en Application, infra tras interfaz, controller fino
- [ ] Tests verde + aislamiento tenant + dual-BD si toca EF
- [ ] OpenAPI + i18n ES/EN + auditoría + ProblemDetails
- [ ] License-check OSS + `dotnet format` + ESLint OK
- [ ] Docs actualizadas (`README` si cambia arquitectura)
- [ ] Escenarios OpenSpec satisfechos y hallazgos OWASP tratados (ver §14-§16)
- [ ] Controles no verificables registrados como pruebas pendientes, nunca como PASS

---

Las secciones 12-17 provienen del paquete `opencode-sdd-owasp-starter` (integrado 2026-11-27) y **complementan** sin sustituir los §1-§11. Los artefactos OpenSpec (`openspec/`) conviven con `specs/`: el protocolo §1 sigue siendo obligatorio; el orquestador y los agentes usan OpenSpec como capa de seguimiento de cambios.

## 12. Metodología OpenSpec (capa de orquestación)

1. Lee las especificaciones existentes en `openspec/specs/` y `specs/` antes de tocar nada.
2. Para cambios nuevos, crea primero la propuesta OpenSpec (`proposal.md`, deltas de `specs/`, `design.md`, `tasks.md`) antes de implementar.
3. Mantén coherentes todos los artefactos del cambio; el orquestador (`development-orchestrator`) es responsable de actualizarlos.
4. No comiences implementación con decisiones críticas sin resolver.
5. Cada tarea debe tener un único agente propietario, dependencias explícitas, rutas afectadas y criterios de aceptación verificables.
6. No supongas que todos los componentes (backend, web, móvil, BD) están presentes: descubre la estructura real del repositorio antes de planificar o editar.

## 13. Arquitectura y límites (refuerzo)

- Las reglas de negocio pertenecen al dominio; no las dupliques en controladores o UI.
- FluentValidation valida entradas: no sustituye a autenticación ni autorización.
- Los handlers CQRS deben respetar autorización y aislamiento de tenant **tanto en Commands como en Queries**.
- No introduzcas dependencias ni patrones nuevos sin justificar necesidad y compatibilidad con el diseño existente (y sin pasar por §9 Política OSS).

## 14. Baseline de seguridad obligatoria

Antes de trabajar, lee `.opencode/security/OWASP-SECURITY-BASELINE.md`.

- Backend/API y web: **OWASP ASVS 5.0.0, objetivo L2**; seleccionar controles L3 adicionales por riesgo. (Fixedfy: L1 era obligatorio, L2 objetivo — se eleva a L2.)
- Móvil: perfiles **OWASP MAS-L2 + P**; MAS-R selectivo según amenazas.
- Persistencia: requisitos ASVS aplicables + CIS Benchmark del motor (SQL Server / PostgreSQL).
- Privacidad: RGPD/LOPDGDD (ver §3 PII).

## 15. Reglas multi-tenant (refuerzo)

- **Nunca confíes en un `TenantId`/`OrganizationId` enviado por el cliente** como fuente de autoridad: deriva el contexto desde el JWT/`ITenantContext` y valida la relación usuario-tenant.
- Aplica aislamiento en Commands, Queries, repositorios, SQL directo, procesos en segundo plano, cachés, ficheros, exportaciones e informes.
- Los query filters globales de EF **no son la única defensa** si existen caminos para omitirlos (SQL crudo, `IgnoreQueryFilters`, jobs).
- Añade pruebas negativas de acceso cruzado entre tenants (ya obligatorias en §3).

## 16. Reglas de agentes (implementadores y auditores)

Implementadores (`*-implementer`):
- Trabajan solo las tareas asignadas por el orquestador; inspeccionan y confirman rutas reales antes de editar.
- No modifican `AGENTS.md`, `.opencode/**`, `openspec/config.yaml`, `specs/**` ni artefactos del cambio.
- No asumen propiedad de archivos compartidos ni de migraciones asignadas a otro agente.
- Reportan archivos modificados, pruebas ejecutadas, resultados, desviaciones y limitaciones.
- No hacen push, publican paquetes, despliegan ni ejecutan migraciones en entornos compartidos o producción.

Auditores OWASP (`owasp-*-auditor`, `owasp-security-coordinator`):
- Subagentes de **solo lectura**: no editan, escriben, ejecutan shell ni lanzan otros agentes.
- Cada hallazgo necesita evidencia concreta, ubicación, escenario de explotación, impacto, confianza y referencia de estándar verificable.
- Distinguir: hallazgo **confirmado** / **sospecha** / **no verificable**. Análisis estático por sí solo no declara cumplimiento.

## 17. Idioma

Responde y genera documentación en español, salvo que una convención del repositorio o un identificador técnico requieran inglés (el código i18n mantiene ES+EN según §8).

> Si una instrucción de usuario contradice este archivo, advierte y pide confirmación antes de violarlo.
