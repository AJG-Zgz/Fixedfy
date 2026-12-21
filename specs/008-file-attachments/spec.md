# Spec 008: File — Adjuntos de la incidencia (subida, listado y descarga segura)

> **Estado**: APROBADA (2026-12-21, por el usuario; D1–D9 ratificadas con la aprobación).
> **Rama**: `feat/specs-008-file-attachments` (creada desde `main` `8331464`).
> **Referencia**: `docs/roadmap-mvp.md` Fase 2. Depende de: 003 (permisos, cuota, auditoría), 006 (`Incident`, `IFileStorage`, `LocalFileStorage`, fixture/api-client).
> **Áreas**: backend (contexto File + Ticketing), frontend-web, mobile.
> **Tamaño**: M.

## 1. Contexto

- **Bounded context**: `File` (primera spec del contexto), orquestada desde Ticketing: los adjuntos son hijos de la raíz `Incident` (AGENTS §2: hijas solo vía raíz).
- **Base disponible**: `IFileStorage` (Save/OpenRead/TestConnection) + `LocalFileStorage` ya implementados en 001/006; `IQuotaGuard.AllowAddAttachment(tenant, bytes)` con `NoOpQuotaGuard` (Billing off) y `MockBillingProvider` (§6). El catálogo 003 **no cambia** (D1).
- **Decisiones aprobadas (D1–D9)**:
  - **D1 — Permisos reusados**: subir = `Incident:Comment` (el adjunto es parte de la conversación); descargar/ver = `Incident:View`. Catálogo 003 intacto.
  - **D2 — Estados**: adjuntar permitido en `Open/InProgress/Resolved`; bloqueado en `Closed` → `409 Incident.InvalidTransition` (consistente con D8-007: historial congelado).
  - **D3 — Validación**: allowlist MIME `pdf, png, jpeg, gif, webp, txt, csv, zip, docx, xlsx`; límite **10 MB/fichero**; **magic bytes** (sniffing de contenido, fail-closed) además del MIME declarado → `413 Attachment.TooLarge` / `415 Attachment.InvalidType`.
  - **D4 — Persistencia**: tabla `Attachments` (Id, OrganizationId, IncidentId, StorageKey opaco, FileName saneado ≤255 sin separadores, ContentType validado, SizeBytes, UploadedBy, CreatedAt); migración `AddAttachments`. Clave **nunca** derivada del nombre del fichero; nunca ruta física en API.
  - **D5 — Descarga**: `GET /api/v1/attachments/{key}` con lookup tenant-scoped attachment→incident + `Incident:View` → **404 uniforme** si invisible. `Content-Disposition: attachment` por defecto; inline solo imágenes seguras con `X-Content-Type-Options: nosniff` + `Content-Security-Policy: sandbox`.
  - **D6 — Cuota**: `IQuotaGuard.AllowAddAttachment(tenant, bytes)` antes de persistir (NoOp si Billing off); uso actual = suma `SizeBytes` por org; excedido → `403 QuotaExceeded` (§6).
  - **D7 — Borrado/retención/antivirus**: fuera de alcance MVP (v1.1); el diseño por puertos permite el hook ClamAV futuro.
  - **D8 — Transporte**: `multipart/form-data`, un fichero por request, filename del part saneado.
  - **D9 — Eventos**: `IncidentAttachmentAdded` (IncidentId, OrganizationId, AttachmentId, SizeBytes, OccurredAt — sin PII) sembrado para 009.
- **Fuera de alcance**: borrado de adjuntos, reemplazo/versionado, antivirus real (ClamAV v1.1), previsualización de Office/PDF en móvil, adjuntos en comentarios (los adjuntos son de la incidencia), S3/Azure providers (el puerto ya los prevé), retención RGPD de adjuntos.

## 2. Actores y permisos (catálogo 003, sin cambios)

| Acción | Reporter | Agent | TenantAdmin |
|---|---|---|---|
| Subir adjunto (`Incident:Comment`) | ✅ (no Closed) | ✅ | ✅ |
| Ver listado en detalle / descargar (`Incident:View`) | ✅ | ✅ | ✅ |

Autorización por políticas evaluadas contra BD por petición (003); el estado (D2) lo aplica Domain; el tenant se deriva del JWT.

## 3. Modelo de dominio

- **`Attachment`** (entidad hija de `Incident`, solo vía raíz): `Id` (VO `AttachmentId`), `StorageKey` (VO `StorageKey` — opaco, 1..128, formato clave del proveedor, nunca contiene `..`/separadores de ruta absolutos), `FileName` (VO `AttachmentFileName` — 1..255, sin `\` `/` ni caracteres de control, trim), `ContentType` (VO `StoredContentType` — solo valores de la allowlist D3), `SizeBytes` (long > 0, ≤ 10 MB), `UploadedBy` (ActorId), `CreatedAt` (clock). Índice `(OrganizationId, IncidentId, CreatedAt)` + lookup por `StorageKey` (tenant-scoped).
- **`Incident.AddAttachment(...)`**: valida D2 (no Closed → `Incident.InvalidTransition`), crea la hija vía raíz, emite `IncidentAttachmentAdded` (D9). La validación de tipo/tamaño es **Application** (allowlist D3 con magic bytes); Domain valida forma y estado.
- **Prohibiciones**: sin `DbContext` en Api/Application; sin SQL de motor; sin ruta física expuesta; Ticketing no conoce proveedores de storage (solo puertos).

## 4. Historias de usuario (Given/When/Then)

### US-1: Subir adjunto

- **Given** un member con `Incident:Comment` y una incidencia `Open`
- **When** `POST /api/v1/incidents/{id}/attachments` (multipart, un fichero pdf de 2 MB)
- **Then** `201 Created + Location: /api/v1/incidents/{id}/attachments/{attachmentId}` con `{id, file-name, content-type, size-bytes, uploaded-by-email, created-at}`; auditado `IncidentAttachmentAdded` (sin contenido en el diff); evento emitido; visible en el detalle.
- **Given** la incidencia en `Closed` → **When** subir → **Then** `409 Incident.InvalidTransition` (D2).
- **Given** un fichero de 11 MB o tipo `exe`/`html` → **Then** `413 Attachment.TooLarge` / `415 Attachment.InvalidType` (magic bytes fallan aunque el MIME declarado sea pdf → fail-closed).
- **Given** un Reporter → **Then** puede subir (D1); sin `Incident:Comment` → `403`.
- **Given** id ajeno/inexistente → **Then** `404 IncidentNotFound` uniforme.
- **Given** cuota de storage agotada (Billing on) → **Then** `403 QuotaExceeded` (D6); con Billing off nunca ocurre.

### US-2: Descargar adjunto

- **Given** un member con `Incident:View` de la incidencia propietaria
- **When** `GET /api/v1/incidents/{id}/attachments/{attachmentId}`
- **Then** `200` con el contenido, `Content-Type` validado, `Content-Disposition: attachment; filename="…"`, `X-Content-Type-Options: nosniff`, `Content-Security-Policy: sandbox` (inline solo para imágenes seguras).
- **Given** un attachmentId ajeno/inexistente, o member sin `Incident:View` → **Then** `404` uniforme (sin oráculo).
- **Given** el mismo attachmentId pedido con JWT de otro tenant → **Then** `404` (aislamiento estricto). **El `storageKey` jamás sale del backend** (Enmienda 1: el servidor lo resuelve internamente; el cliente solo conoce `attachmentId`).

### US-3: Listado en el detalle

- **Given** una incidencia con adjuntos
- **When** `GET /api/v1/incidents/{id}` → **Then** `200` con `attachments: [{id, file-name, content-type, size-bytes, uploaded-by-email, created-at}]` DESC por creación; un member con `Incident:View` los ve todos.

## 5. API

| Método y ruta | Auth | Éxito | Errores |
|---|---|---|---|
| `POST /api/v1/incidents/{id}/attachments` (multipart `file`) | `Incident:Comment` | `201` + Location + cuerpo | 401 · 403 · 404 · 409 (D2) · 413 `Attachment.TooLarge` · 415 `Attachment.InvalidType` · 403 `QuotaExceeded` (D6) |
| `GET /api/v1/incidents/{id}/attachments/{attachmentId}` | `Incident:View` (vía incidente) | `200` stream con cabeceras seguras | 401 · 404 uniforme |
| `GET /api/v1/incidents/{id}` (extendido) | `Incident:View` | `200` + `attachments` | idem 006/007 |

No breaking: campo nuevo `attachments` en el detalle. Swagger + fixture canónico + api-clients regenerados (patrón 006/007). ProblemDetails ES/EN con códigos `Attachment.TooLarge`/`Attachment.InvalidType` nuevos en `AttachmentTexts` (o sección de `IncidentTexts` — decide el implementador siguiendo el patrón).

## 6. Web (frontend-web)

- **Detalle**: sección "Adjuntos" — listado (nombre, tipo, tamaño legible, fecha, autor), botón subir (file picker, solo si caller puede comentar y estado ≠ Closed), indicador de progreso, preview inline de imágenes (`<img>` con URL autenticada via blob del api-client), descarga del resto; errores 409/413/415/403 mapeados con `t()`.
- i18n `incident.attachment.*` ES/EN; tests Vitest+RTL ≥70% (subida éxito + errores mapeados, listado, preview solo imágenes, anti-XSS con nombres de fichero como texto plano).

## 7. Mobile (Expo)

- **`[id].tsx`**: sección adjuntos — subir con `expo-document-picker` (si disponible en el proyecto; si no, decide alternativa mínima y documenta), listado, preview de imágenes, descarga/compartir del resto (patrón autenticado, sin URL pública); cache invalidada tras subir.
- i18n ES/EN; Jest con anti-XSS (nombres como texto plano); typecheck/lint/i18n-check; `PENDING_DYNAMIC_TEST` en dispositivo si aplica.

## 8. i18n keys (ES/EN)

- Backend: `Attachment.TooLarge`, `Attachment.InvalidType` (+ acción de auditoría `IncidentAttachmentAdded`).
- Web/móvil: `incident.attachment.{add,addButton,empty,name,size,type,download,preview,tooLarge,invalidType,quota}` etc.

## 9. Tests de aceptación (mínimos)

- **Domain (unit ≥80%)**: `Attachment` como hija vía raíz, bloqueo en Closed (D2), VOs (StorageKey/AttachmentFileName/StoredContentType), evento con campos exactos.
- **Application (unit)**: allowlist D3 con magic bytes (pdf/png/jpeg reales vs exe/html con MIME mentiroso → fail-closed), límite 10 MB, cuota (`IQuotaGuard` fake: allow/deny), guard de estado, persistencia con clave del storage fake; errores uniformes; validadores.
- **Integración (Api, dual-BD)**: US-1…US-3 completos; matriz de permisos (Reporter sube, todos descargan, sin permiso → 403/404); aislamiento A-no-ve-B (descarga cross-tenant → 404); Closed → 409; cabeceras seguras de la descarga; LocalFileStorage roundtrip real en test (con raíz temporal).
- **Seguridad negativa**: MIME mentiroso (exe como pdf) rechazado; `StorageKey` malformado/ajeno → 404; filename con `../` y control chars saneado; sin ruta física en ninguna respuesta; download sin `Incident:View` → 404 uniforme.
- **Web (≥70%) y móvil (Jest)**: §6/§7 con anti-XSS.

## 10. Auditoría y observabilidad

- Subida auditada (`IncidentAttachmentAdded`, diff `{attachment-id, file-name-saneado, size-bytes}` — **sin contenido**); descarga auditada como lectura si el pipeline 003 lo hace (verificar patrón; lecturas sin auditoría en 007 — mantener consistencia y documentar). Logs Serilog sin PII ni contenido de ficheros.
