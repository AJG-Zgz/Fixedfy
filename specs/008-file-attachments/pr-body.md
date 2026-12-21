Closes specs/008-file-attachments.

## Resumen

Adjuntos de la incidencia (spec 008, contexto File): subida multipart con validación segura de contenido (allowlist MIME + magic bytes fail-closed), cuota de almacenamiento vía `IQuotaGuard.AllowAddAttachment`, descarga autorizada por incidente con cabeceras seguras, listado de metadatos en el detalle, web + móvil con preview.

## Alcance

- **Domain**: hija `Attachment` (solo vía raíz, patrón `_comments`), VOs fail-closed (`StorageKey` sin separadores/`..`, `AttachmentFileName` saneado, `StoredContentType` allowlist cerrada), guard D2 (bloqueado en `Closed`), evento `IncidentAttachmentAdded`.
- **Application**: `FileContentValidator` puro (magic bytes: pdf/png/jpeg/gif/webp/PK para zip-docx-xlsx; heurística byte NUL para textuales; límite 10 MB sin buffer completo), `FileNameSanitizer`, `UploadIncidentAttachment` con orden determinista (404→403→409→cuota→413/415), descarga y listado; auditoría sin contenido.
- **Infrastructure**: tabla `Attachments` (patrón sombras de comentarios, índices únicos-tenant + compuestos, sin FK), lookup de descarga, migración `AddAttachments` con **Designer neutro — lección 007 validada en SQL Server real**.
- **Api**: `POST /incidents/{id}/attachments` (rechazo temprano >10 MB → 413, nunca 500), `GET /incidents/{id}/attachments/{attachmentId}` con cabeceras D5 (`nosniff`, `CSP: sandbox`, `Content-Disposition` RFC 5987; inline solo imágenes), detalle +`attachments`, `AttachmentTexts` ES/EN, guardián swagger (49/49), fixture canónico + api-clients regenerados.
- **Web**: sección Adjuntos (subida condicionada por estado+capacidad, preview de imágenes con blob autenticado y revoke, descarga segura), 591/591 tests.
- **Mobile**: sección Adjuntos con picker del SDK (`expo-file-system@58`, **sin dependencias nuevas**), preview `file://` privado, descarga a caché, 610/610 tests Jest.

## Enmienda 1 (documentada)

La descarga es por `GET /api/v1/incidents/{id}/attachments/{attachmentId}` (no por clave de storage): **el `storageKey` jamás sale del backend** — el cliente solo conoce `attachmentId`. La anti-fuga está probada por scan en las tres capas (Api, web, móvil). El roadmap declaraba la ruta por clave; la enmienda preserva y refuerza D4/D5.

## Verificación

- **T7 spec↔código**: 4/4 requirements, escenarios cubiertos (MIME mentiroso → 415, 404 uniforme cross-tenant/ajeno/inexistente, 409 Closed, cuota 403, roundtrip LocalFileStorage real dual). **No critical; 2 warnings triageados** (Enmienda 1 ACCEPTED — mejora de seguridad; barrera de rol en Application ACCEPTED — consecuencia de D1).
- **Bugs reales corregidos en vuelo**: `IFileContentValidator` sin registrar en DI (solo lo destapan los tests de integración); bug del mock TDZ en móvil (andamiaje de test).
- `PENDING_DYNAMIC_TEST` en dispositivo móvil registrado (picker real, multipart streamado, preview físico) — declarado, no PASS.

## Checklist AGENTS §11

- [x] Spec + plan + tasks enlazados (specs/008 + openspec archive 2026-12-21)
- [x] Hijas vía raíz, casos de uso en Application, infra tras puertos, endpoints finos
- [x] Tests verde + aislamiento tenant (descarga cross-tenant → 404) + dual-BD
- [x] OpenAPI (multipart documentado) + i18n ES/EN + auditoría sin contenido + ProblemDetails ES/EN
- [x] **Sin dependencias nuevas** (§9 — picker ya venía con Expo)
- [x] `dotnet format` + ESLint OK; escenarios OpenSpec satisfechos
