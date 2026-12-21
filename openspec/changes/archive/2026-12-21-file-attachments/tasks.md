# Tareas: file-attachments (spec 008)

> Espejo ejecutable de `specs/008-file-attachments/tasks.md` (T1–T8). Un único Owner por tarea; sin solapamiento de ficheros entre tareas paralelas.
> Marca `[x]` solo con test en verde (dual-BD y aislamiento donde toca).

## Backend

- [x] T1 Domain: hija `Attachment` (VOs `AttachmentId`/`StorageKey`/`AttachmentFileName`/`StoredContentType`), `Incident.AddAttachment` con guard D2, evento `IncidentAttachmentAdded`
  - Owner: backend-implementer
  - Depends on: none
  - Scope: `backend/src/Fixedfy.Domain.Ticketing/**` + tests
  - Acceptance: unit ≥80% nuevo; D2 en Closed; VOs fail-closed; build/format limpios.
  - ✅ **Evidencia** (commit `330bed6`): 289/289 tests; cobertura nuevo ≥80%; VOs fail-closed con allowlist expuesta para T2/T3; hija vía raíz patrón `_comments`; evento sin PII.

- [x] T2 Application: `UploadIncidentAttachment` (cuota + allowlist/magic bytes + IFileStorage + hija vía raíz), lookup de descarga, detalle +`attachments`, validadores
  - Owner: backend-implementer
  - Depends on: T1
  - Scope: `backend/src/Fixedfy.Application.Ticketing/**` + `backend/src/Fixedfy.Application/**` (solo si un puerto pide ajuste) + tests
  - Acceptance: unit ≥80% nuevo; magic bytes fail-closed; sin DbContext; errores uniformes (404→403→409→cuota→413/415).
  - ✅ **Evidencia** (commit `6d2d265`): 301/301 tests; cobertura 95,6%/83,1%; magic bytes fail-closed con MIME mentiroso probado; orden de errores determinista; auditoría sin contenido; contrato T3/T4 entregado.

- [x] T3 Persistence: `AttachmentConfiguration`, lookup por StorageKey tenant-scoped, migración `AddAttachments` (Designer neutro — lección 007)
  - Owner: database-implementer
  - Depends on: T2
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` + Migrations + tests dual-BD
  - Acceptance: migración aditiva sin deriva; dual-BD verde (incl. aislamiento de descarga y roundtrip LocalFileStorage real).
  - ✅ **Evidencia** (commit `ec4f3f0`): 401/401 dual (migración validada en SQL Server — lección 007 confirmada), offline 355/355, roundtrip real con LocalFileStorage, contenedores limpiados.

- [x] T4 Api: `POST /{id}/attachments` (multipart), `GET /attachments/{key}` con cabeceras seguras, detalle extendido, textos ES/EN, guardián swagger + fixture
  - Owner: backend-implementer
  - Depends on: T3
  - Scope: `backend/src/Fixedfy.Api/**` + `backend/tests/Fixedfy.Api.Tests/**`
  - Acceptance: dual-BD real; cabeceras probadas; seguridad negativa (MIME mentiroso, `../`, cross-tenant 404); regresión completa; format limpio.
  - ✅ **Evidencia** (commit `f9b4c27`): Api.Tests 522/522 dual; Enmienda 1 (descarga por attachmentId, anti-fuga storageKey probada); bug DI corregido; fixture byte-idéntico + api-clients.

## Web y móvil

- [x] T5 Web: sección adjuntos (subir condicionado, listado, preview imágenes, descarga), api-client por fixture, i18n, tests
  - Owner: web-implementer
  - Depends on: T4
  - Scope: `frontend-web/src/features/incidents/**`, fixtures/api-client, i18n, tests
  - Acceptance: Vitest+RTL ≥70% nuevo; anti-XSS (filenames texto plano); paridad i18n; lint/build/typecheck.
  - ✅ **Evidencia** (commit `b4f064b`): 591/591 tests; cobertura nuevo 100% líneas; i18n paridad; anti-XSS y sin storageKey en DOM.

- [x] T6 Mobile: sección adjuntos (picker del SDK sin deps nuevas, preview/descarga autenticada), cache invalidada, i18n, tests Jest
  - Owner: mobile-implementer
  - Depends on: T4
  - Scope: `mobile/src/features/ticketing/**`, `mobile/app/**`, `mobile/src/i18n/**`, tests
  - Acceptance: Jest verde con anti-XSS; typecheck/lint/i18n-check; PENDING_DYNAMIC_TEST en dispositivo si aplica.
  - ✅ **Evidencia** (commit `2dc3016`): Jest 610/610; 5 gates verdes; guards de seguridad (0 `/storage/i` en schemas — Enmienda 1 verificada); picker sin deps nuevas; PENDING_DYNAMIC_TEST en dispositivo → T7.

## Verificación y cierre

- [x] T7 Verificación spec↔código (`openspec-verify-change`)
  - Owner: orquestador
  - Depends on: T6
  - Acceptance: requirements/escenarios del delta satisfechos o triageados.
  - ✅ **Evidencia**: No critical; 2 warnings triageados (W1 Enmienda 1 ACCEPTED; W2 barrera de rol ACCEPTED); PENDING_DYNAMIC_TEST en dispositivo registrado.

- [x] T8 Cierre: triage, sync de specs, archivo y PR
  - Owner: orquestador
  - Depends on: T7
  - Acceptance: triage; sync `openspec/specs/file-attachments/`; archivo; PR base `main`. Tras fusionar 008: auditoría OWASP de puerta de Fase 2 (005–008) con `owasp-security-coordinator`.
  - ✅ **Evidencia** (commits `3c7eeac` + archivo): triage; sync (4 requirements a `openspec/specs/file-attachments/`, validate passed); archivo `2026-12-21-file-attachments`; PR a `main`.
