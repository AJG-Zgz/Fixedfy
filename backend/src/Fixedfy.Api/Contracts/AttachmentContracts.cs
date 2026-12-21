namespace Fixedfy.Api.Contracts;

/// <summary>
/// Cuerpo 201 de <c>POST /api/v1/incidents/{id}/attachments</c> (spec 008 US-1/D1–D9): metadatos
/// del adjunto creado (entidad hija devuelta por el comando). El <c>file-name</c> es el SANEADO
/// (D8: separadores/control/traversal eliminados por Application y persistido tal cual); el
/// <c>content-type</c> es el CANÓNICO de la allowlist D3 (minúsculas, sin parámetros — el que
/// confirman las magic bytes, no el declarado por el cliente). El email del uploader llega por
/// join en lectura con <c>IIncidentReadEnricher</c> (D8; cadena vacía si el id no se resuelve
/// dentro del tenant). Kebab-case del <see cref="Setup.JsonSetup"/> global.
/// <para>
/// SEGURIDAD (D4 + Enmienda 1 RATIFICADA, AGENTS §7): NO expone la clave de storage (opaca del
/// proveedor, jamás derivada del nombre) ni ruta física alguna. La cabecera <c>Location</c> y la
/// DESCARGA apuntan al recurso de negocio creado
/// (<c>/api/v1/incidents/&#123;id&#125;/attachments/&#123;attachmentId&#125;</c> — el cliente solo
/// conoce el <c>attachmentId</c>; la clave opaca JAMÁS viaja en ninguna respuesta, tampoco en el
/// listado del detalle, US-3).
/// </para>
/// </summary>
public sealed record UploadAttachmentResponse(
    Guid Id,
    Guid IncidentId,
    string FileName,
    string ContentType,
    long SizeBytes,
    Guid UploadedBy,
    string UploadedByEmail,
    DateTimeOffset CreatedAt);

/// <summary>
/// Adjunto proyectado en el detalle de la incidencia (spec 008 US-3): <c>attachments</c> de
/// <see cref="IncidentDetailResponse"/> — metadatos DESC por creación (los últimos primero), con
/// email del uploader por join en lectura (D8). SIN clave de storage ni ruta física (D4 +
/// Enmienda 1): la descarga usa <c>GET /api/v1/incidents/&#123;id&#125;/attachments/&#123;attachmentId&#125;</c>
/// con el propio <c>Id</c> y el incidente propietario es el detalle (la entidad hija no porta la
/// relación: la fija la raíz, AGENTS §2).
/// </summary>
public sealed record AttachmentItemResponse(
    Guid Id,
    string FileName,
    string ContentType,
    long SizeBytes,
    Guid UploadedBy,
    string UploadedByEmail,
    DateTimeOffset CreatedAt);
