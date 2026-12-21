# Spec 017: Security hardening — correcciones de la auditoría OWASP de Fase 2

> **Estado**: APROBADA (2026-12-21, por el usuario — lote de correcciones del acta `specs/audits/2026-12-21-owasp-fase2.md`).
> **Rama**: `feat/specs-017-security-hardening` (desde `main` `d64b520`).
> **Origen**: auditoría OWASP de puerta de Fase 2 (005–008) — 6 avisos ACCEPTED + 6 sugerencias de higiene. **Sin cambios funcionales de producto.**
> **Tamaño**: M (lote de correcciones pequeñas en 4 áreas, sin solapamiento de ficheros).
> **Nota**: DB-002/BE-201 (interceptor de escritura tenant en `SaveChanges`) NO va aquí — es criterio de aceptación de la 016 `persistence-uow` (el UoW es el punto natural del interceptor).

## 1. Contexto

La auditoría (5 informes, 2 familias) confirmó 0 críticos de código y 6 avisos accionables. Este lote los corrige junto con las sugerencias baratas, **sin introducir dependencias nuevas ni cambios de contrato API** (salvo el 429 de rate limiting, que es un código RFC estándar).

**Decisión de producto registrada (BE-RGPD-01, fuera de alcance aquí)**: el contenido de negocio (comentarios, adjuntos, incidencias) pertenece al **tenant**; el self-service RGPD (`GET /me/export`, `DELETE /me`) cubre la identidad del titular (la anonimización ya rompe la atribución). Ampliar el export es débito v1.1 si producto lo decide.

## 2. Alcance por área (un owner por área, en paralelo)

### Backend (T1 — `backend-implementer`)

| ID | Corrección | Detalle |
|---|---|---|
| BE-DO-01 | **Rate limiting de subida de adjuntos** | Reutilizar el patrón `RateLimitGate`/`IRateLimiter` de 004 (MemoryRateLimiter) con partición por actor (`sub`) sobre `POST /incidents/{id}/attachments`; excedido → `429` con `Retry-After` (ProblemDetails ES/EN, nuevo código `Attachment.RateLimited` o el patrón existente de 429 de Identity — reusar). Valorar (y documentar la decisión) un limiter global HTTP para los endpoints de negocio de 005–008. Sin deps nuevas (el paquete ya está en 004). |
| BE-INTEG-01 | **Guard de asignación** | `SaveWithAssigneeGuardAsync` en el repositorio (`WHERE Id AND OrganizationId AND AssignedTo IS NULL`, patrón probado del status guard); carrera → mismo `409 Incident.AlreadyAssigned`; un solo evento. Test de concurrencia dual-BD (dos assign paralelos → exactamente un 200 + un 409). |
| BE-AUD-01 | **Minimizar diffs de auditoría** | `IncidentAuditingBehavior` (título de creación fallida → longitud) y `TaxonomyAuditingBehavior` (name/description → longitud), patrón `bodyLength` ya existente. Tests que fijen que ningún diff contiene texto libre del usuario. |
| BE-STOR-01 | **`SafeExtensions` completo** | Mapear docx/xlsx/csv (higiene: los adjuntos hoy nacen `.bin`). |

### Base de datos (T2 — `database-implementer`)

| ID | Corrección | Detalle |
|---|---|---|
| DB-001 | **Retirar seed de migración** | Eliminar el `InsertData` de `test-tenant` de `AddTenancySchema` (sin despliegues productivos previos; BDs dev ya sembradas pueden limpiarse a mano o dejar el registro — documento la decisión) + test "migración limpia → 0 organizaciones" en BD fresh. El seed dev queda exclusivamente en `DevSeedRunner` (gateado). |
| DB-003 | **Credenciales fail-fast en deploy** | `docker-compose.yml`: `${APPPG_PASSWORD:?}` / `${POSTGRES_PASSWORD:?}` (sin defaults silenciosos); `01-roles.sql` sin `PASSWORD` literal (el rol se crea sin password y el bootstrap asigna el secreto externo — documenta el patrón elegido). Prueba: `docker compose config` sin env → error. |
| DB-004 | **Append-only de `AuditLogs`** | `01-roles.sql`: revocar `UPDATE`/`DELETE` sobre `AuditLogs` al rol de app (INSERT/SELECT conservados). Verificar que ningún flujo de producción hace delete/update sobre auditoría (ya verificado por el auditor: 0 usos). |
| DB-005 | **Dedup en `Hydrate`** | Duplicar-protección por Id antes de `AddRange` en `_comments`/`_attachments` + test de doble `GetAsync` en el mismo scope (proyección sin duplicados). |

### Web (T3 — `web-implementer`)

| ID | Corrección | Detalle |
|---|---|---|
| WEB-003 | **Basename en `saveAttachmentBlob`** | Aplicar el split de `\`/`/` del espejo `privacy/lib/download.ts` (o extraer helper compartido si el patrón lo permite) + test `download="../x"` → `x`. |
| WEB-004 | **`.env.example`** | Crear `frontend-web/.env.example` (`VITE_API_BASE_URL=http://localhost:7000` comentado, alineado con el proxy de `vite.config.ts`). |

### Móvil (T4 — `mobile-implementer`)

| ID | Corrección | Detalle |
|---|---|---|
| MOB-001 | **Purga de adjuntos al cerrar sesión** | En `signOut`/`onSessionExpired` (vía `attachment-transfer` o el namespace de caché `attachmentId--`): borrar los ficheros escritos. Test de integración: escribir adjunto → logout → `Paths.cache` sin ficheros. Guard estático si el patrón lo permite. |
| MOB-002 | **Backup del SO** | `app.json`: `android.allowBackup: false` (o `dataExtractionRules` que excluyan los adjuntos) + exclusión de backup iOS para la caché de adjuntos. Documentar que el manifest efectivo se verifica en el primer build nativo (`PENDING_DYNAMIC_TEST`). |

## 3. Fuera de alcance

DB-002/BE-201 (016) · BE-RGPD-01 (decisión registrada; ampliación débito v1.1) · WEB-001 (débito 015 con receta) · BE-CHEAT-01/BE-DOS-02 (v1.1) · DB-006/BE-301 (Roslyn v1.1) · MOB-S01–S04 · BE-DEF-01 · BE-303.

## 4. Criterios de aceptación global

Sin regresiones (todas las suites en verde: Api.Tests, Application, Infrastructure, web, móvil) · dual-BD donde toca EF · sin dependencias nuevas · i18n ES/EN para cualquier texto nuevo (429) · `dotnet format`/ESLint limpios · escenarios del delta satisfechos · nada de lo NOT_VERIFIABLE declarado como PASS.

## 5. Tests de aceptación (mínimos)

- **T1**: test de concurrencia assign dual-BD (1×200 + 1×409); test 429 con `Retry-After` en subida; tests de diffs minimizados; build/format.
- **T2**: BD fresh migrada → 0 organizaciones; `docker compose config` sin env falla; rol sin UPDATE/DELETE en AuditLogs; dedup de Hidratar.
- **T3**: test basename; `.env.example` presente.
- **T4**: test de purga al logout; `app.json` con allowBackup false; gates móviles verdes.
