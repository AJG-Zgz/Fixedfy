# Fixedfy — Gestión de incidencias multi-dominio

Fixedfy es una aplicación de gestión de incidencias **multi-dominio** (soporte IT, atención al cliente, mantenimiento general),
**multi-tenant** y **multi-idioma** (ES/EN).

Backend en **C# (.NET 8)** con frontend **totalmente independiente**: web en **React + TypeScript** y móvil en **React Native + Expo**.

> Principios: **Spec-Driven Development (SDD) estricto + DDD + SOLID + Clean Architecture**.
> Seguridad prioritaria. **100% librerías Open Source** (aprobadas por OSI). Licencia **Apache-2.0**.

---

## 1. Objetivo

Permitir a cualquier organización:

- Registrar incidencias desde web o móvil.
- Clasificarlas por categoría / prioridad configurables por tenant.
- Asignarlas, seguir su ciclo de vida, comentar y adjuntar ficheros.
- Notificar cambios y controlar SLA con escalados.
- Explotar datos con Kanban, filtros e informes.
- (Opcional) Controlar planes, suscripciones y cuotas por tenant vía Billing configurable.

Lo que Fixedfy **no es** en v1: no es Jira (sin sprints), no es CRM, no es facturación fiscal.

## 2. Roles y permisos (RBAC)

| Rol | Descripción | Permisos clave |
|-----|-------------|----------------|
| `TenantAdmin` | Administrador de la organización | Configura categorías, estados, prioridades, SLA, planes, usuarios, cierra tenants |
| `Agent` | Técnico / resolutor | Ve cola asignable, toma tickets, cambia estado, comenta interno/público |
| `Reporter` (Cliente) | Reportante | Crea tickets de su tenant, ve solo los suyos, comenta, reabre |
| `Auditor` (solo lectura, futuro) | Supervisión | Solo lectura + exportación |

Matriz resumida:

- `Incident:Create` → todos los roles autenticados.
- `Incident:Assign / Transition / InternalComment` → Agent + Admin.
- `Tenant:Configure / User:Manage / Billing:Manage` → solo Admin.
- Aislamiento total por `OrganizationId` en cada query. Sin `OrganizationId` no hay dato.

Autenticación obligatoria en todos los accesos salvo `GET /health` y `GET /`.

## 3. Funcionalidades MVP (v1)

### 3.1. Core Ticketing
- CRUD de incidencias: título, descripción Markdown, categoría, prioridad (`Critical/High/Medium/Low`), adjuntos.
- Flujo ITIL simple: `Open → InProgress → Resolved → Closed` + `Reopened`.
  - `Open → InProgress` (Agent/Admin, al asignar).
  - `InProgress → Resolved` (Agent/Admin).
  - `Resolved → Closed` (Reporter confirma o auto-cierre por SLA) / `Resolved → Reopened`.
- Asignación manual + auto-asignación por categoría (round-robin v1).
- Categorías y prioridades **configurables por tenant** (Admin).
- Comentarios públicos / internos + historial auditable de cambios.
- Adjuntos: imágenes, PDF, logs (límite por plan). Ver §7.

### 3.2. Notificaciones y SLA
- Canales v1: **Email (SMTP/SendGrid) + Push (Expo Push) + In-app**.
- Eventos: creada, asignada, comentada, cambio estado, SLA en riesgo, SLA vencido, cuota excedida.
- `SlaPolicy` por prioridad + categoría: `timeToRespond` / `timeToResolve`, calendario laboral v1 simple.
- Escalado: si vence sin respuesta → reasigna a supervisor + notifica.

### 3.3. Dashboard e informes
- Kanban por estado, lista con filtros (estado, prioridad, categoría, asignado, fechas, texto).
- Detalle con timeline.
- Informes v1: MTTR, MTBF por categoría, SLA compliance %, backlog por agente.

### 3.4. Seguridad (prioridad)
- `JWT access (15 min) + refresh rotativo (7 días, httpOnly)`, hash `Argon2id/BCrypt`.
- **2FA TOTP** opcional, obligatorio para Admin. Ver §7.2 (resumen funcional spec 004).
- RBAC granular por permiso, auditoría de toda mutación (`who/when/what/tenant`).
- Cifrado en tránsito (TLS), secretos solo por env/secret manager, rate-limit + lockout.
- RGPD: derecho olvido, exportación, retención configurable, minimización PII en logs.
- Futuro: SSO/OIDC (Entra ID / Keycloak), cifrado en reposo a nivel columna PII.

### 3.5. Fuera de MVP (roadmap)
SSO, SMS/Twilio, chat en vivo, SLA con calendarios complejos, IA triage, facturación fiscal, auditor nativo.

## 4. Arquitectura

```
[React Web] ─┐
             ├─ HTTPS/REST+JSON (OpenAPI) ─> [ASP.NET Core API .NET8]
[Expo Móvil]─┘                                        │ EF Core
                                                      ├─> SQL Server / PostgreSQL (agnóstico)
                                                      ├─> Storage S3-compat / Azure Blob
                                                      └─> SMTP + Expo Push
```

- **Clean Architecture + DDD por Bounded Context.** `Domain` no depende de nada. `Application` orquesta casos de uso. `Infrastructure` implementa EF, mails, storage. `Api` son controladores finos.
- Comunicación síncrona REST v1. Eventos de dominio in-process (`MediatR`); bus externo (RabbitMQ/ServiceBus) solo roadmap.
- Frontends **independientes**: no comparten código con backend, solo contrato OpenAPI. Web y móvil comparten tipos generados desde OpenAPI.

### 4.1. Bounded Contexts (DDD)

| Contexto | Responsabilidad | Agregados / VO clave |
|----------|-----------------|----------------------|
| **Ticketing** | Ciclo de vida incidencia | `Incident, Comment, Category, Priority`, VO `IncidentStatus, TicketId` |
| **Identity & Tenancy** | Orgs, usuarios, roles | `Organization, User, Membership, Role` |
| **Notification** | Avisos + SLA watchers | `Notification, SlaPolicy, Escalation` |
| **File** | Adjuntos abstractos | `Attachment`, VO `StorageKey, Mime` |
| **Reporting** | Lecturas dashboard | Read models `IncidentStats, SlaCompliance` (CQRS lectura) |
| **Billing** (configurable) | Planes, suscripciones, cuotas | `Plan, Subscription, Invoice, TenantQuota`, `IBillingPolicy` |

Regla de oro: **Ticketing nunca referencia a Billing**. Solo usa la abstracción `IQuotaGuard.AllowCreateTicket()` + eventos `QuotaExceeded`. Si Billing está desactivado, el guard siempre permite.

Lenguaje ubicuo en `docs/ubiquitous-language.md` (ES/EN).

## 5. Stack tecnológico (100% OSS)

| Capa | Elección v1 | Alternativa |
|------|-------------|-------------|
| Backend | .NET 8, ASP.NET Core REST, EF Core, MediatR, FluentValidation, Serilog | .NET 9 cuando sea LTS validado |
| BD | **Agnóstica vía EF Core**: SQL Server + PostgreSQL (proveedor por env). SQLite solo dev/test | — |
| Auth | JWT + refresh, ASP.NET Identity (stores propios), TOTP 2FA | OIDC/SSO futuro |
| Web | React 18 + TypeScript + Vite, React Query, React Router, Zustand, i18next, Vitest+Playwright | — |
| Móvil | React Native + Expo + Expo Router, offline-first lectura + cola creación | — |
| Docs API | OpenAPI/Swagger (Swashbuckle), versionado `/api/v1` | — |
| Storage | Abstracción `IFileStorage`: Local (dev) / S3-compat / Azure Blob | — |
| Email/Push | SMTP/SendGrid + Expo Push Service | — |
| Infra | Docker + Docker Compose, GitHub Actions CI/CD | Azure App Service + ACR |
| Test | xUnit + FluentAssertions + Testcontainers, Vitest, Jest/Detox (móvil) | — |

> **Política OSS estricta:** solo dependencias con licencia aprobada por OSI (MIT, Apache-2.0, BSD, etc.). Prohibidas librerías propietarias o con telemetría cerrada. CI falla si `dotnet list package` / `npm license-checker` detecta licencia no permitida. Ver `AGENTS.md`.

Prerrequisitos: .NET 8 SDK, Node 20+, Docker Desktop, Expo CLI/Go, Git.

## 6. Estructura monorepo

```
fixedfy/
  README.md
  AGENTS.md
  specs/                 # SDD: una carpeta por feature (spec.md, plan.md, tasks.md)
    001-create-incident/
  docs/
    ubiquitous-language.md
    api-conventions.md
    threat-model.md
  backend/
    src/
      Fixedfy.Domain/               # Entidades, VO, eventos, sin dependencias
      Fixedfy.Application/          # Casos uso, puertos, DTOs
      Fixedfy.Infrastructure/       # EF Core, repos, mails, storage, billing mock/manual
      Fixedfy.Api/                  # Controllers, auth, Swagger, middlewares
    tests/
  frontend-web/
    src/ (features/, components/, i18n/, api-client generado)
  mobile/
    app/ (expo-router) + src/
  deploy/
    docker-compose.yml
    Dockerfile.api
  .github/workflows/ci.yml
```

## 7. Quickstart (dev)

```bash
git clone <repo> fixedfy
cd fixedfy

# 1. API + Postgres + MailHog en Docker (http base):
docker compose -f deploy/docker-compose.yml up -d --build
#    API:      http://localhost:7000/            (info: service-name/api-version/docs-url)
#    Swagger:  http://localhost:7000/swagger     (OpenAPI json: /swagger/v1/swagger.json; solo Development)
#    Salud:    /health/live y /health/ready      (ready comprueba BD + almacenamiento)
#    MailHog:  http://localhost:8025
#    Si 5432 está ocupado por otro proyecto: arranca con POSTGRES_HOST_PORT=5433.

# 1b. TLS de desarrollo (https://localhost:7001 del contrato):
powershell -File deploy/make-dev-cert.ps1
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.tls.yml up -d

# 2. Web:
cd frontend-web && npm install
cp .env.example .env.local    # VITE_API_BASE_URL dev (mismo repo: copy deploy\.. en Windows)
npm run dev                   # sin .env.local: same-origin (la API debe servirse bajo el mismo origen)

# 3. Móvil:
cd mobile && npm install && npx expo start
```

Variables mínimas (`backend/src/Fixedfy.Api/appsettings.Development.json` + env; la clave real que
consume la app es `ConnectionStrings__Database` — verificado; el stack Docker ya inyecta las suyas):

```env
Database__Provider=Postgres        # o SqlServer; Sqlite SOLO dev/test (rechazado en Production)
ConnectionStrings__Database=Host=localhost;Port=5432;Database=fixedfy;Username=fixedfy;Password=fixedfy
Storage__Provider=Local            # Local | S3 | AzureBlob
Billing__Enabled=false
Billing__Provider=Mock             # Mock | Manual | Stripe(roadmap)
# --- auth (spec 002) — valores por defecto seguros; solo cambia lo necesario ---
# Jwt__Issuer=Fixedfy             # debe coincidir entre emisor y validador
# Jwt__Audience=FixedfyApi
# Jwt__SigningKeyPath=%TEMP%\fixedfy-jwk.json   # dev/test: PEM generado si no existe
# Jwt__SigningKeyPem=...          # Production: PEM PKCS#8 (Key Vault/env); obligatorio
# Auth__AccessTokenMinutes=15
# Auth__RefreshTokenDays=7
# Auth__LockoutMaxAttempts=5
# Auth__LockoutWindowMinutes=15
# Auth__RateLimitLoginMax=10
# Auth__RateLimitWindowMinutes=15
# Argon2__MemoryKb=65536          # OWASP: 64 MiB, 3 iteraciones, paralelismo 4
# Database__Seed=true             # usuario dev; SOLO Development/Test
# Smtp__Host=localhost            # mailhog en el stack Docker (localhost:1025); VACÍO/ausente =
#                                 # canal de email DESHABILITADO (fail-closed: el job de entrega
#                                 # de notificaciones no consume la cola — tick Skipped)
# Smtp__Port=1025
# Smtp__EnableSsl=false           # TLS implícito (SMTPS); MailHog dev no lo usa
# Smtp__Username=                 # solo si el servidor exige autenticación (vacío = anónimo)
# Smtp__Password=                 # SOLO env/KeyVault en entornos reales; jamás en código
# Smtp__FromAddress=noreply@fixedfy.test   # obligatorio junto a Smtp__Host para activar el canal
# Smtp__FromName=Fixedfy
# Notification:EmailDelivery:DefaultLanguage=es   # fallback del idioma de plantillas si el
#                                                 # usuario no tiene PreferredLanguage (spec 009)
# ExpoPush__Enabled=false
# --- 2FA y retención RGPD (spec 004) — ver §7.2 ---
# Identity:TwoFactor:EncryptionKey=...      # base64 de 32 bytes. OBLIGATORIA en Production:
#                                           # el arranque falla sin ella (validación ValidateOnStart).
#                                           # En Development el repo trae una clave fija SOLO-DEV en
#                                           # appsettings.Development.json (nunca reutilizar fuera de dev).
# Identity:TwoFactor:EnforceForTenantAdmin=true   # default true (D8). En Development está a false para
#                                                 # no bloquear el quickstart (ver §7.1).
# Retention:DeactivatedUsers:Enabled=true   # default true: anonimiza desactivados al vencer retención
# Retention:DeactivatedUsers:Days=90        # default 90; debe ser >= 1
```

### 7.1 Autenticación en dev (spec 002)

Con `Database__Seed=true` (por defecto en Development) el arranque crea el tenant `test-tenant` y la
cuenta ficticia **`admin@fixedfy.test` / `Admin123!`**. No son credenciales de producción: el seed
solo se compone en Development/Test y en Production la API exige `Jwt__SigningKeyPem`.

**2FA para admins (D8):** 2FA TOTP es obligatorio para `TenantAdmin` por defecto
(`Identity:TwoFactor:EnforceForTenantAdmin=true`), pero en Development está desactivado
(`false` en `appsettings.Development.json`) para no bloquear el quickstart: el seed
`admin@fixedfy.test` sigue operativo sin enrolar un segundo factor. Con el login en dos pasos
(§7.2), si el flag estuviera activo el login devolvería un challenge 2FA en vez de sesión completa.

**Email de notificaciones (spec 009):** en Development, `appsettings.Development.json` activa el
canal SMTP contra **MailHog** (`Host=localhost`, `Port=1025`, `EnableSsl=false`, sin credenciales,
`FromAddress=noreply@fixedfy.test`, `FromName=Fixedfy`) — interfaz web en http://localhost:8025 con
el compose del quickstart. El envío de emails de notificaciones (US-3) corre en un job de fondo
(~30 s): sin `Smtp__Host` (o sin `Smtp__FromAddress`) el canal queda **DESHABILITADO** (fail-closed):
el tick del job es `Skipped`, la cola de email NO se consume y NO se queman reintentos. El idioma
de la plantilla es el `PreferredLanguage` del destinatario (default `es`, editable con
`PATCH /api/v1/me` — spec 009 D5); `Notification:EmailDelivery:DefaultLanguage` es solo el fallback
si el perfil llega vacío.

```bash
# Login: devuelve access-token/expires-in y establece la cookie httpOnly refreshToken.
# (Ejemplos sobre el TLS de desarrollo; el base http de Docker es http://localhost:7000.)
curl -k -i -c cookies.txt -H 'Content-Type: application/json' \
  -d '{"email":"admin@fixedfy.test","password":"Admin123!"}' \
  https://localhost:7001/api/v1/auth/login

# Uso del access token en un endpoint protegido.
curl -k -i -H "Authorization: Bearer $ACCESS_TOKEN" https://localhost:7001/__test-only/tenant-required

# Refresh: consume y ROTA la cookie; reutilizar la anterior responde 401 TokenReused.
curl -k -i -b cookies.txt -c cookies.txt -X POST https://localhost:7001/api/v1/auth/refresh

# Logout: sin query revoca la sesión actual; ?all=true revoca todas.
curl -k -i -b cookies.txt -X POST -H "Authorization: Bearer $ACCESS_TOKEN" \
  'https://localhost:7001/api/v1/auth/logout?all=true'
```

Notas de contrato:

- JSON en kebab-case (`access-token`, `expires-in`); errores RFC 7807 con `code` estable
  (`InvalidCredentials`, `AccountLocked` + `retry-after-seconds`, `RateLimitExceeded` + `Retry-After`,
  `RefreshExpired`, `TokenReused`, `MissingRefreshToken`, `NoActiveMembership`, `ValidationFailed`).
- El refresh token **nunca** aparece en el cuerpo; solo en la cookie `refreshToken`
  (`HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth`). El cliente guarda el access token en
  memoria, jamás en `localStorage`.
- Tras 5 fallos consecutivos la cuenta se bloquea 15 min; el login se limita a 10 intentos por
  IP+email cada 15 min. `dotnet test --filter "Requires!=docker"` cubre estos flujos con SQLite; la
  verificación dual-BD real (Postgres + SQL Server) corre en el job de CI
  `backend-integration-dual-db`.

### 7.2. 2FA y privacidad (spec 004)

Resumen funcional (detalle completo y criterios en `specs/004-identity-2fa-rgpd/spec.md`):

- **Login en dos pasos:** si la cuenta tiene 2FA activado, `POST /api/v1/auth/login` ya no devuelve
  sesión completa; devuelve `two-factor-required` con un `two-factor-token` de vida corta y el
  cliente debe completar con `POST /api/v1/auth/2fa/verify` (código TOTP o código de recuperación).
- **TOTP para admins: obligatorio; para el resto: opcional.** Un `TenantAdmin` sin 2FA no obtiene
  sesión de administración (flag `Identity:TwoFactor:EnforceForTenantAdmin`, §7.1); cualquier otro
  usuario puede activarlo voluntariamente vía `POST /api/v1/me/2fa/setup` + `/activate`.
- **Códigos de recuperación de un solo uso:** al activar 2FA se generan códigos que sustituyen al
  TOTP si no tienes el autenticador a mano; cada código se consume con un solo uso y se pueden
  regenerar (`POST /api/v1/me/2fa/recovery-codes/regenerate`).
- **Derechos RGPD:** `GET /api/v1/me/export` descarga tus datos y `DELETE /api/v1/me` solicita la
  eliminación (desactivación) de tu cuenta.
- **Retención configurable:** las cuentas desactivadas se anonimizan al vencer el plazo
  `Retention:DeactivatedUsers:Days` (90 por defecto, mínimo 1) si
  `Retention:DeactivatedUsers:Enabled` (true por defecto). Con retención desactivada no hay job.

La clave de cifrado del secreto TOTP (`Identity:TwoFactor:EncryptionKey`, base64 de 32 bytes) es
obligatoria en Production y se valida al arranque (fail-fast); la clave fija del repo solo vale en
Development.

Migraciones agnósticas. Spec 001 no definía tablas (decisión P1); **spec 002 añade la migración
`AddIdentitySchema`** (`Users`, `RefreshTokens`, `AuditLogs`), aplicable tanto a Postgres como a SQL
Server. Desde `backend/` (ahí vive `.config/dotnet-tools.json` con `dotnet-ef` 8.0.11 fijado; desde la
raíz del repo caería en una herramienta global):

```bash
cd backend
dotnet ef migrations add <Nombre> --project src/Fixedfy.Infrastructure --startup-project src/Fixedfy.Api
dotnet ef database update --project src/Fixedfy.Infrastructure --startup-project src/Fixedfy.Api   # solo dev local
```

Para SQL Server basta cambiar `Database__Provider=SqlServer` y la connection string. Prohibido SQL crudo específico de un motor en `Domain/Application`; solo en `Infrastructure` tras interfaz.

## 8. Configuración multi-tenant, i18n y Billing

- Tenant se resuelve por `X-Tenant-Slug` + claim `tenant_id` del JWT. Todo repositorio filtra por `OrganizationId`. Tests de aislamiento obligatorios.
- i18n: `es` por defecto, `en` completo. Backend usa `IStringLocalizer`, web/móvil `i18next` + `expo-localization`. Nuevas keys requieren ES+EN.
- Billing configurable:
  - `Billing:Enabled=false` → todo ilimitado, sin checks (ideal self-hosted).
  - `Enabled=true` → `IBillingProvider` (`Mock` dev, `Manual` transferencia con activación por Admin, `Stripe` roadmap).
  - Admin define por Plan: `maxUsers, maxTickets/mes, maxStorageGB, slaPremium`.
  - Superar cuota → `403 QuotaExceeded` + evento → Notification avisa al Admin del tenant.

## 9. Desarrollo con SDD (resumen)

Flujo bloqueante impuesto por `AGENTS.md`:

```
specs/NNN-feature/spec.md (qué + criterios aceptación)
  → plan.md (diseño, contextos afectados, contrato API)
  → tasks.md (TDD por tarea)
  → código + tests → PR con link a spec
```

Sin spec aprobada no hay código. Ver `AGENTS.md` para reglas DDD/SOLID, convenciones REST, EF agnóstico y compounding.

## 10. Calidad, tests y CI

- Cobertura mínima: 80% Domain/Application backend, 70% front web.
- Backend: xUnit unidad + integración con Testcontainers (Postgres **y** SQL Server en CI).
  - Estado actual (change `identity-2fa-rgpd`, spec 004): **896 tests offline en verde** en la
    máquina de desarrollo (`dotnet test --filter "Requires!=docker"`); la verificación dual-BD
    formal (Postgres + SQL Server) corre en el job de CI `backend-integration-dual-db`.
- Frontend: Vitest + Testing Library + Playwright (web), Jest + Detox/Maestro (móvil).
- Lint/format: `dotnet format`, ESLint+Prettier, Husky pre-commit.
- CI (`ci.yml`): build → test dual-BD → license-check OSS → sonar → docker build → push imagen.

## 11. Seguridad y RGPD (resumen operativo)

Ver §3.4 + `docs/threat-model.md`. OWASP ASVS L1 obligatorio, L2 objetivo. Logs sin PII, auditoría 2 años, backups cifrados, `SECURITY.md` para reportes.

Cabeceras de la API (spec 001, tarea 9.4, testeadas en `Fixedfy.Api.Tests/Security`): `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, CSP estricta en respuestas de datos (`default-src 'none'`; la UI Swagger solo en Development relaja a `'self' + unsafe-inline/eval`), `Referrer-Policy: no-referrer`, `Permissions-Policy` denegando APIs de navegador, `Cross-Origin-Resource-Policy/Opener-Policy: same-origin`, HSTS (`max-age=31536000; includeSubDomains`, sin preload) **solo Production sobre HTTPS real** y CORS por allowlist en configuración (sin orígenes = sin cross-origin). La CSP del **bundle web estático** la emite el servidor de estáticos que lo sirva (contenedor de spec 015), no `Fixedfy.Api` — decisión D6 cerrada en `deploy/README.md`.

## 12. Roadmap

- v1.0 MVP: lo descrito aquí.
- v1.1: SSO/OIDC, adjuntos directos S3 presigned, calendario SLA avanzado.
- v1.2: Stripe real, facturas, offline escritura con sync conflicto, app tablets.
- v2: IA triage/sugerencias, bus eventos externo, multi-región.

## 13. Agentes y flujo SDD + OWASP (paquete `opencode-sdd-owasp-starter`)

Integrado el 2026-11-27. Configuración de agentes OpenCode que orquesta el flujo SDD con auditoría OWASP independiente (reglas detalladas en `AGENTS.md` §12-§17):

```text
.opencode/
  agents/          perfiles: development-orchestrator, technical-architect, security-architect,
                   backend/database/web/mobile-implementer, owasp-*-auditor, owasp-security-coordinator
                   (+ fixedfy-* propios: spec-verifier, security-verifier, etc.)
  security/        OWASP-SECURITY-BASELINE.md + FINDING-REPORT-TEMPLATE.md
  workflows/       SECURITY-GATES.md (puertas) + TASK-CONTRACT.md (contrato de tareas)
  commands/        /spec /plan /tasks /implement (verificación: subagentes fixedfy-*-verifier y auditores OWASP)
openspec/
  config.yaml.example   reglas para fusionar con `openspec init`
  templates/            plantillas proposal / design / spec-delta / tasks
examples/
  openspec-change/      ejemplo completo de cambio SDD (tenant-isolation)
opencode.jsonc.example  activa el orquestador como agente por defecto
```

Decisiones del paquete:

- **ASVS 5.0.0 L2** objetivo para backend/API/web (L3 por riesgo); **MAS-L2 + P** para móvil; BD guiada por ASVS aplicable + CIS Benchmark del motor.
- **Multi-tenancy** como requisito transversal de máxima prioridad.
- **Auditores** de solo lectura (permisos de runtime, no solo prompt); **orquestador** solo edita `openspec/**` y delega; **implementadores** no tocan specs ni baseline.
- Un informe de agentes **no es certificación** ASVS/MASVS: `NOT_VERIFIABLE ≠ PASS`, y los hallazgos críticos confirmados bloquean el cierre salvo excepción documentada.

Primera prueba recomendada (revisa antes las rutas de los agentes frente a la estructura real del monorepo):

1. `/openspec-explore` → 2. `/openspec-propose` → 3. revisión diseño/seguridad → 4. `/openspec-apply-change` (delegando en implementadores) → 5. auditoría OWASP → 6. correcciones + `/openspec-verify-change` → 7. `/openspec-archive-change`.

Referencias: [OpenCode Agents](https://opencode.ai/docs/agents) · [OpenCode Permissions](https://opencode.ai/docs/permissions) · [OpenSpec Setup](https://openspec.dev/docs/setup) · [OWASP ASVS](https://asvs.owasp.org/) · [OWASP MAS Profiles](https://mas.owasp.org/Profiles/) · [OWASP MASVS](https://mas.owasp.org/MASVS/)

## 14. Contribuir

1. Lee `AGENTS.md` (obligatorio para humanos e IAs).
2. Crea spec en `specs/` y pide revisión.
3. Sigue Conventional Commits (`feat(ticketing): ...`), PR pequeño, tests en verde + license-check.
4. Todo texto user-facing en ES+EN.

## 14. Licencia

**Apache-2.0** — ver `LICENSE`. Al contribuir aceptas la concesión de patente de Apache-2.0 y que tu aporte será 100% OSS compatible.
