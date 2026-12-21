# Tasks 008: File — Adjuntos

> Spec: `specs/008-file-attachments/spec.md` · Plan: `specs/008-file-attachments/plan.md`
> Marca `[x]` solo con test en verde. Un único Owner por tarea. PR con `Closes specs/008`.
> Dependencia global: 007 fusionada (`main` `8331464`).

## Backend

- [x] **T1 — Domain: entidad hija Attachment y evento** — Owner: `backend-implementer` — Depends: none
  - ✅ **Evidencia** (commit `330bed6`): 12 ficheros solo en Domain.Ticketing + tests (4 VOs fail-closed: `StorageKey` rechaza separadores/`..`, `AttachmentFileName` rechaza control/`..`/>255, `StoredContentType` allowlist D3 cerrada con 10 consts + `AllowedValues` expuestos; `Attachment` hija vía raíz con patrón `_comments`; `Incident.AddAttachment` con guard D2 en Closed; evento D9 sin PII). **Tests 289/289** (56 nuevos + regresión 005/006/007); cobertura nuevo ≥80% (VOs 100%, Attachment 93,75% — hueco ctor EF); build/format limpios.
  - Paths: `backend/src/Fixedfy.Domain.Ticketing/` (VOs `AttachmentId`/`StorageKey`/`AttachmentFileName`/`StoredContentType`; hija `Attachment` solo vía raíz; `Incident.AddAttachment` con guard D2; evento `IncidentAttachmentAdded`) + tests.
  - Aceptación: unit ≥80% código nuevo; D2 en Closed; VOs fail-closed; build/format limpios; sin regresión.
- [x] **T2 — Application: upload/download/list con validación y cuota** — Owner: `backend-implementer` — Depends: T1
  - ✅ **Evidencia** (commit `6d2d265`, 2 sesiones): `FileContentValidator` puro (magic bytes fail-closed: pdf/png/jpeg/gif/webp/PK para zip-docx-xlsx; familia textual por MIME + heurística byte NUL; límite 10 MB por Stream.Length sin buffer completo; no-seekable → 400), `FileNameSanitizer` (`../x.pdf` → `.-x.pdf`), `UploadIncidentAttachment` con orden determinista (404 → 403 → 409 D2 sin leer stream → cuota → 413/415 → save → hija vía raíz), `IAttachmentReader` + descarga 404 uniforme, detalle +`attachments` (sin StorageKey, DESC), auditoría sin contenido. **Tests 301/301** (regresión 006/007); cobertura ensamblado 95,6% líneas / 83,1% ramas (nuevo ≥90% salvo DTOs); build/format sln limpios. Fix de test: `Error` de Domain es `readonly record struct` nullable → `!.Value.Code` (contrato Domain intacto).
  - Paths: `backend/src/Fixedfy.Application.Ticketing/` o `backend/src/Fixedfy.Application/` (comando `UploadIncidentAttachment` (flujo: incidente tenant-scoped → D2 → cuota D6 → allowlist+magic bytes D3 → `IFileStorage.SaveAsync` → hija vía raíz → persistir → auditoría sin contenido), query de descarga (attachment→incidente por StorageKey tenant-scoped), detalle con `attachments`; servicio puro de validación de ficheros; validadores) + tests.
  - Aceptación: unit ≥80%; magic bytes fail-closed; sin DbContext; errores uniformes.
- [x] **T3 — Persistence: tabla Attachments, migración y lookup de descarga** — Owner: `database-implementer` — Depends: T2
  - ✅ **Evidencia** (commit `ec4f3f0`, 2 sesiones): `AttachmentConfiguration` (sombras patrón comentarios, índices `UX_Attachments_OrganizationId_StorageKey` + compuesto, sin FK), filtro tenant `EF.Property` antes de la convención, `GetAsync` hidrata `_attachments` (`AttachmentCollection.Hydrate`), `EfAttachmentReader` con doble barrera, enricher con emails de UploadedBy, DI registrado. Migración `AddAttachments` **con Designer neutralizado — lección 007 validada**: `MigrateAsync` aplicó en SQL Server real (estructura en INFORMATION_SCHEMA/sys.indexes + roundtrip completo con `LocalFileStorage` real). **Tests**: offline **355/355**, dual **401/401** (Postgres + SQL Server), build/format limpios, contenedores efímeros limpiados. Bug de test corregido (carga vía `GetAsync`, no query cruda — la hidratación de `_attachments` solo va por el repositorio).
  - Paths: `backend/src/Fixedfy.Infrastructure/Persistence/` (`AttachmentConfiguration`, repos/lookup por StorageKey tenant-scoped, hijo vía campo privado de la raíz como comentarios) + migración `AddAttachments` (**Designer neutro — lección 007**) + tests dual-BD (migración, índices, aislamiento, roundtrip LocalFileStorage real con raíz temporal).
  - Aceptación: migración aditiva sin deriva; dual-BD verde; sin SQL de motor.
- [x] **T4 — Api: endpoints de adjuntos, detalle extendido, cabeceras seguras** — Owner: `backend-implementer` — Depends: T3
  - ✅ **Evidencia** (commits parciales + `f9b4c27`, 4 sesiones): `POST /{id}/attachments` multipart (rechazo temprano >10 MB por Content-Length + cap `FormOptions.MultipartBodyLengthLimit` → 413, nunca 500), `GET /{id}/attachments/{attachmentId}` con cabeceras D5 (`nosniff`, `CSP: sandbox`, `Content-Disposition` con RFC 5987 y filename saneado; inline solo png/jpeg/gif/webp), detalle +`attachments`, `AttachmentTexts` ES/EN, guardián swagger 49/49, fixture byte-idéntico (`907259E1…`) + api-clients regenerados. **Enmienda 1 aplicada**: descarga por `attachmentId` — `storageKey` jamás serializado (anti-fuga probada por scan en todas las respuestas). **Tests**: Api.Tests **522/522 dual** (69+69 por motor; offline 383/383) · Application 301/301 · build/format sln limpios · contenedores limpiados. **Bug real corregido**: `IFileContentValidator` sin registrar en DI (los unit de Application no lo destapaban — handler construido a mano). Baseline reconciliado: 497/364/133 pre-008 (mi estimación 490/67 era errónea; 0 regresiones). 
  - Paths: `backend/src/Fixedfy.Api/` (`POST /{id}/attachments` multipart, `GET /attachments/{key}` con `Content-Disposition`/`nosniff`/CSP-sandbox, detalle +`attachments`, `AttachmentTexts` ES/EN, TenancyProblemWriter 409/413/415/403, OpenApi examples multipart + guardián + fixture/api-clients) + tests Api.Tests (integración dual-BD US-1…US-3, matriz permisos, aislamiento descarga, seguridad negativa).
  - Aceptación: dual-BD real; cabeceras probadas; regresión completa; format limpio.

## Web y móvil

- [ ] **T5 — Web: adjuntar, listar y previsualizar** — Owner: `web-implementer` — Depends: T4
  - Paths: `frontend-web/src/features/incidents/` (sección adjuntos: subir con picker para holders de `Incident:Comment` en estado ≠ Closed, listado, preview imágenes via blob autenticado, descarga resto, errores mapeados), api-client por fixture, i18n, tests.
  - Aceptación: Vitest+RTL ≥70% nuevo; anti-XSS (nombres texto plano); paridad i18n; lint/build/typecheck.
- [ ] **T6 — Mobile: adjuntar y previsualizar** — Owner: `mobile-implementer` — Depends: T4
  - Paths: `mobile/src/features/ticketing/` + pantallas (sección adjuntos, subir con picker existente del SDK — sin deps nuevas no declaradas, preview/descarga autenticada), i18n, tests Jest (anti-XSS).
  - Aceptación: Jest verde; typecheck/lint/i18n-check; cache invalidada tras subir; PENDING_DYNAMIC_TEST en dispositivo si aplica.
- [ ] **T7 — Verificación spec↔código** — Owner: orquestador (`openspec-verify-change`) — Depends: T6
  - Aceptación: requirements/escenarios del delta satisfechos o triageados.
- [ ] **T8 — Cierre (triage + archivo + PR)** — Owner: orquestador — Depends: T7
  - Aceptación: triage; sync `openspec/specs/file-attachments/`; archivo; PR base `main`. Tras fusionar 008: **auditoría OWASP de puerta de Fase 2 (005–008)** con `owasp-security-coordinator`.
