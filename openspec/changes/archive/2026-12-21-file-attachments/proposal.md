# Propuesta: file-attachments (spec 008)

## Por qué

La incidencia necesita evidencia: capturas, logs, presupuestos. El roadmap Fase 2 cierra el core de Ticketing con adjuntos en el contexto File. La base ya existe (003: cuota y permisos; 006: `Incident`, `IFileStorage`+`LocalFileStorage` operativos, fixture/api-client); 008 añade la entidad hija `Attachment`, la validación segura de contenido (MIME+magic bytes), la cuota de almacenamiento y los endpoints de subida/descarga con cabeceras seguras.

## Qué cambia

- **Subida**: `POST /api/v1/incidents/{id}/attachments` (multipart, 1 fichero) — holders de `Incident:Comment`, estados `Open/InProgress/Resolved` (Closed → 409, D2); allowlist MIME (D3) + magic bytes fail-closed; límite 10 MB → `413 TooLarge`; tipo inválido → `415 InvalidType`; cuota `IQuotaGuard.AllowAddAttachment` → `403 QuotaExceeded` (D6).
- **Descarga**: `GET /api/v1/attachments/{key}` — autorización por incidente (tenant-scoped + `Incident:View`) → 404 uniforme; `Content-Disposition: attachment` + `nosniff` + `CSP: sandbox`; inline solo imágenes seguras (D5).
- **Listado**: detalle `GET /{id}` gana `attachments` (metadatos).
- **Dominio**: hija `Attachment` solo vía raíz, VOs `StorageKey`/`AttachmentFileName`/`StoredContentType`, guard D2, evento `IncidentAttachmentAdded` (D9).
- **Persistencia**: tabla `Attachments` + migración `AddAttachments` (Designer neutro — lección 007), dual-BD.
- **Web/móvil**: adjuntar, listar, previsualizar imágenes, descargar resto; i18n ES/EN; anti-XSS (nombres como texto plano).

## Alcance y fuera de alcance

Sin PII nueva (emails solo en metadatos de lectura). Fuera: borrado, antivirus real (ClamAV v1.1), providers S3/Azure, adjuntos en comentarios, retención RGPD de adjuntos.

## Componentes afectados

`backend/src/Fixedfy.Domain.Ticketing` · `backend/src/Fixedfy.Application.Ticketing` (+ `Fixedfy.Application` puertos existentes) · `backend/src/Fixedfy.Infrastructure/Persistence` + Migrations · `backend/src/Fixedfy.Api` · `frontend-web/src/features/incidents` · `mobile/src/features/ticketing` + pantallas · api-clients vía fixture canónico · sin cambios en Identity/Billing ni artefactos protegidos.

## Riesgos principales

- **Descarga**: superficie de ataque principal → autorización por incidente + cabeceras (nosniff/CSP) + inline solo imágenes; tests de aislamiento cross-tenant (404 uniforme).
- **Upload malicioso**: MIME mentiroso → magic bytes fail-closed; `../` y control chars → saneado del filename; path traversal imposible por claves opacas; límite de tamaño antes de buffer.
- **Cuota**: suma SizeBytes por org; NoOp con Billing off.
- **Migración**: Designer Npgsql-flavored (lección 007) → neutralizar y validar dual inmediato.

Seguridad: ASVS 5.0.0 L2 (validación de ficheros, autorización de descarga, cabeceras). IDs exactos en la auditoría de puerta de Fase 2 (tras 008).

## Compatibilidad y despliegue

Aditivo (tabla nueva, campo nuevo en detalle). Sin dependencias nuevas (§9). Reversión: revert del PR.
