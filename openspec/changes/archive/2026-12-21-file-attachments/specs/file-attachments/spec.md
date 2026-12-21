# Delta de especificación: file-attachments

## Purpose

Permitir adjuntar ficheros a una incidencia con validación segura de contenido (allowlist MIME + magic bytes), cuota de almacenamiento, descarga autorizada por incidente con cabeceras seguras y listado de metadatos en el detalle.

## ADDED Requirements

### Requirement: Subida de adjuntos validada y con cuota

El sistema SHALL permitir `POST /api/v1/incidents/{id}/attachments` (multipart/form-data, un fichero) a holders de `Incident:Comment` sobre incidencias en `Open/InProgress/Resolved` (`Closed` → `409 Incident.InvalidTransition`), aceptando solo los MIME de la allowlist `pdf/png/jpeg/gif/webp/txt/csv/zip/docx/xlsx` verificados por magic bytes (fail-closed ante contenido que no coincida con el MIME declarado) y tamaño ≤ 10 MB (`413 Attachment.TooLarge` / `415 Attachment.InvalidType`), con cuota `IQuotaGuard.AllowAddAttachment` antes de persistir (excedida → `403 QuotaExceeded`); y SHALL responder `201 Created` + `Location` + metadatos (id, file-name saneado, content-type, size-bytes, uploaded-by-email, created-at), con diff de auditoría SIN el contenido del fichero.

#### Scenario: Subida válida
- **GIVEN** un Reporter y una incidencia `Open`
- **WHEN** sube un pdf de 2 MB vía multipart
- **THEN** `201` + Location; auditado `IncidentAttachmentAdded` (id/nombre/tamaño, sin contenido); evento emitido; visible en el detalle

#### Scenario: Contenido que no coincide con el MIME declarado
- **GIVEN** un fichero `exe` renombrado a `.pdf`
- **WHEN** se sube
- **THEN** `415 Attachment.InvalidType` (magic bytes fail-closed) y nada se persiste

#### Scenario: Límites y estado
- **GIVEN** un fichero de 11 MB, o la incidencia en `Closed`
- **WHEN** se sube
- **THEN** `413 Attachment.TooLarge` / `409 Incident.InvalidTransition` respectivamente; cuota agotada → `403 QuotaExceeded` (con Billing off, nunca ocurre)

### Requirement: Descarga autorizada por incidente con cabeceras seguras

El sistema SHALL permitir `GET /api/v1/incidents/{id}/attachments/{attachmentId}` solo al holder de `Incident:View` del tenant sobre la incidencia propietaria (lookup tenant-scoped por `attachmentId` + verificación de que la incidencia de la ruta es la propietaria), respondiendo `404` uniforme para inexistente/ajeno/invisible (sin oráculo), con `Content-Disposition: attachment; filename="saneado"`, `X-Content-Type-Options: nosniff` y `Content-Security-Policy: sandbox` (inline solo para imágenes seguras de la allowlist), y SHALL NUNCA exponer rutas físicas ni el `storageKey` (el servidor lo resuelve internamente; el cliente solo conoce `attachmentId`).

#### Scenario: Descarga legítima
- **GIVEN** un Agent con `Incident:View` y el attachment de una incidencia de su tenant
- **WHEN** `GET /api/v1/incidents/{id}/attachments/{attachmentId}`
- **THEN** `200` con contenido y cabeceras seguras

#### Scenario: Aislamiento estricto
- **GIVEN** el mismo attachmentId pedido con JWT de otro tenant, o un member sin `Incident:View`
- **WHEN** `GET`
- **THEN** `404` uniforme (idéntico a inexistente)

### Requirement: Listado de adjuntos en el detalle

El sistema SHALL incluir en `GET /api/v1/incidents/{id}` el campo `attachments` (metadatos: id, file-name, content-type, size-bytes, uploaded-by-email, created-at, DESC) visible para holders de `Incident:View`.

#### Scenario: Detalle con adjuntos
- **GIVEN** una incidencia con 2 adjuntos
- **WHEN** `GET /{id}`
- **THEN** `200` con `attachments` DESC; filename nunca contiene separadores ni control chars (saneado en subida)

### Requirement: Web y móvil para adjuntar y previsualizar

El sistema SHALL ofrecer en web y móvil la sección de adjuntos del detalle: subir (file picker móvil / input web) solo si el caller puede comentar y el estado ≠ Closed, listado de metadatos, previsualización inline de imágenes y descarga del resto vía petición autenticada (sin URLs públicas); y SHALL pintar filenames como texto plano seguro (anti-XSS), con i18n ES/EN y consumo del api-client regenerado desde el fixture canónico.

#### Scenario: Web adjunta y previsualiza
- **GIVEN** un Agent en el detalle de una incidencia `Open`
- **WHEN** sube una imagen y un csv
- **THEN** ambos aparecen en el listado; la imagen tiene preview inline (blob autenticado); el csv solo descarga; un filename con `<script>` se pinta como texto plano

#### Scenario: Móvil adjunta
- **GIVEN** un Reporter en móvil en una incidencia `Open`
- **WHEN** adjunta un pdf desde el picker del SDK
- **THEN** `201`; el listado del detalle se refresca (cache invalidada); las pantallas no usan WebView/HTML para filenames

#### Scenario: Contrato sincronizado
- **GIVEN** los endpoints implementados
- **WHEN** se regeneran los api-clients desde el fixture canónico
- **THEN** `check:api-client` web y móvil en verde, tipos sin `any`, multipart documentado en swagger
