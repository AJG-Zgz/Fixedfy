# Plan 008: File — Adjuntos de la incidencia

> Spec: `specs/008-file-attachments/spec.md` · Tareas: `specs/008-file-attachments/tasks.md`
> Decisiones D1–D9 aprobadas por el usuario (2026-12-21).

## 1. Bounded contexts tocados

| Contexto | Impacto |
|---|---|
| Ticketing | `Attachment` como hija de la raíz `Incident` (vía raíz, patrón `IncidentComment`); guard D2 en `AddAttachment`; evento D9. |
| **File** | Orquestación de subida/descarga (Application: validación MIME+magic bytes, cuota, persistencia por `IFileStorage`); metadatos en tabla `Attachments`; LocalFileStorage ya operativo (001/006) — sin providers nuevos. |
| Billing | `IQuotaGuard.AllowAddAttachment` ya existe (NoOp/Mock) — sin cambios. |

## 2. Agregados y reglas

- **`Attachment`** (hija, solo vía raíz): VOs `AttachmentId`, `StorageKey`, `AttachmentFileName` (saneado), `StoredContentType` (allowlist); `SizeBytes` ≤ 10 MB; `UploadedBy`; `CreatedAt`.
- **`Incident.AddAttachment`**: D2 (Closed → `Incident.InvalidTransition`); evento `IncidentAttachmentAdded` (D9).
- **Validación de contenido (Application)**: allowlist D3 + magic bytes fail-closed (servicio puro testeable); el MIME declarado nunca basta solo.

## 3. Contrato API

`POST /api/v1/incidents/{id}/attachments` (multipart, 1 fichero) → 201+Location · `GET /api/v1/attachments/{key}` → stream con cabeceras seguras (D5) · `GET /incidents/{id}` +`attachments`. Errores: 409 (D2), 413 `Attachment.TooLarge`, 415 `Attachment.InvalidType`, 403 `QuotaExceeded`, 404 uniforme (incl. descarga cross-tenant).

## 4. Migración EF

- **`AddAttachments`** (aditiva): tabla `Attachments` (OrganizationId → convención tenant, IncidentId, StorageKey único-tenant, FileName ≤255, ContentType, SizeBytes, UploadedBy, CreatedAt; índices `(OrganizationId, IncidentId, CreatedAt)` + convención). Sin FK (patrón 006/007). Lección 007: **Designer neutralizado de types Npgsql — validar dual inmediatamente tras generar**.

## 5. i18n

Backend `Attachment.TooLarge`/`Attachment.InvalidType` · web/móvil `incident.attachment.*` — paridad CI.

## 6. Dependencias nuevas

**Ninguna** (§9). Móvil: `expo-document-picker` si ya está en el proyecto; si no, decide alternativa mínima del SDK existente y documenta (sin deps nuevas no declaradas).

## 7. Tests

Domain unit ≥80% (hija vía raíz, D2, VOs, evento) · Application unit (allowlist+magic bytes, cuota, guard) · Api dual-BD (US-1…US-3, matriz permisos, aislamiento descarga, cabeceras, LocalFileStorage roundtrip real) · seguridad negativa (MIME mentiroso, `../`, claves ajenas) · web ≥70% · móvil Jest.

## 8. Riesgos

- Descarga = superficie de ataque principal: autorización por incidente + cabeceras D5 + sin inline salvo imágenes.
- Path traversal: imposible por construcción (claves opacas del puerto); se testea igualmente.
- Upload en memoria: límite 10 MB acotado antes de buffer completo (leer Content-Length y capar el stream).

## 9. Cobertura de verificación

Criterios AGENTS §11: hija vía raíz · puertos File en Application, LocalFileStorage en Infrastructure · dual-BD + aislamiento · OpenAPI + i18n + auditoría + ProblemDetails · api-client regenerado · PENDING_DYNAMIC_TEST en dispositivo declarado, nunca PASS.
