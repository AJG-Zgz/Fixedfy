using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Item de la lista del board compartido (specs 006 US-2 y 007 US-2, D3). SIN descripción: el
/// Markdown solo se expone en el detalle (US-3) — es el contrato estructural que la Api (T4)
/// serializa kebab-case. Los nombres de taxonomía y los emails (creador y ASIGNADO, 007) llegan
/// enriquecidos por <see cref="Ports.IIncidentReadEnricher"/> (join en lectura, D6/D8); un id
/// huérfano se muestra como cadena vacía (nunca datos de otro tenant).
/// </summary>
public sealed record IncidentListItem(
    Guid Id,
    string Reference,
    string Title,
    string Status,
    Guid CategoryId,
    string CategoryName,
    Guid PriorityId,
    string PriorityName,
    Guid? AssignedTo,
    string AssignedToEmail,
    Guid CreatedBy,
    string CreatedByEmail,
    DateTimeOffset CreatedAt)
{
    /// <summary>Nota de contrato para T4/T5: la lista NO lleva descripción (US-2).</summary>
    public const string NoDescriptionByContract = "La lista excluye Description (US-2); solo IncidentDetail la expone.";

    internal static IncidentListItem From(Incident incident, IncidentEnrichment enrichment) => new(
        incident.Id.Value,
        incident.Reference.Value,
        incident.Title.Value,
        incident.Status.Value,
        incident.CategoryId.Value,
        enrichment.CategoryNames.GetValueOrDefault(incident.CategoryId.Value, string.Empty),
        incident.PriorityId.Value,
        enrichment.PriorityNames.GetValueOrDefault(incident.PriorityId.Value, string.Empty),
        incident.AssignedTo?.Value,
        incident.AssignedTo is null
            ? string.Empty
            : enrichment.UserEmails.GetValueOrDefault(incident.AssignedTo.Value, string.Empty),
        incident.CreatedBy.Value,
        enrichment.UserEmails.GetValueOrDefault(incident.CreatedBy.Value, string.Empty),
        incident.CreatedAt);
}

/// <summary>
/// Detalle read-only de una incidencia (specs 006 US-3, 007 US-4 y 008 US-3): cuerpo completo CON
/// <c>Description</c> (Markdown crudo; el render seguro texto-plano es de presentación, D2), el
/// mismo enriquecimiento que la lista y, NUEVO en 007, el ciclo de vida: asignación
/// (<c>assigned-to</c>/<c>assigned-to-email</c>/<c>assigned-at</c>), conversación (<see cref="Comments"/>) y
/// <see cref="Timeline"/> (proyección del AuditLog, D4). NUEVO en 008, los <see cref="Attachments"/>:
/// metadatos de los adjuntos de la incidencia (hijas vía raíz, spec 008 §3) en orden DESC por
/// creación con el email del uploader por join en lectura (D8).
/// </summary>
/// <remarks>
/// <b>D9 en lectura (sin oráculo)</b>: los comentarios INTERNOS solo aparecen si el caller tiene
/// el permiso <c>Incident:CommentInternal</c> — el FILTRADO de comentarios lo aplica Application
/// (<see cref="GetIncidentQueryHandler"/>) y el del timeline lo aplica el reader por flag; el
/// cuerpo es indistinguible entre "no visible" y "no existe" (el elemento simplemente no está).
/// </remarks>
public sealed record IncidentDetail(
    Guid Id,
    string Reference,
    string Title,
    string Description,
    string Status,
    Guid CategoryId,
    string CategoryName,
    Guid PriorityId,
    string PriorityName,
    Guid? AssignedTo,
    string? AssignedToEmail,
    DateTimeOffset? AssignedAt,
    IReadOnlyList<IncidentCommentItem> Comments,
    IReadOnlyList<TimelineEntry> Timeline,
    IReadOnlyList<AttachmentItem> Attachments,
    Guid CreatedBy,
    string CreatedByEmail,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt)
{
    internal static IncidentDetail From(
        Incident incident,
        IncidentEnrichment enrichment,
        bool includeInternalComments,
        IReadOnlyList<TimelineEntry> timeline)
    {
        var comments = incident.Comments
            .Where(comment => includeInternalComments || !comment.IsInternal)
            .Select(comment => IncidentCommentItem.From(comment, enrichment))
            .ToArray();

        // US-3 (008): adjuntos DESC por creación (los últimos primero). Desempate por Id para
        // un orden DETERMINISTA e independiente de collations del motor (dual-BD, AGENTS §4).
        var attachments = incident.Attachments
            .OrderByDescending(attachment => attachment.CreatedAt)
            .ThenByDescending(attachment => attachment.Id.Value)
            .Select(attachment => AttachmentItem.From(attachment, enrichment))
            .ToArray();

        return new IncidentDetail(
            incident.Id.Value,
            incident.Reference.Value,
            incident.Title.Value,
            incident.DescriptionMarkdown.Value,
            incident.Status.Value,
            incident.CategoryId.Value,
            enrichment.CategoryNames.GetValueOrDefault(incident.CategoryId.Value, string.Empty),
            incident.PriorityId.Value,
            enrichment.PriorityNames.GetValueOrDefault(incident.PriorityId.Value, string.Empty),
            incident.AssignedTo?.Value,
            incident.AssignedTo is null
                ? null
                : enrichment.UserEmails.GetValueOrDefault(incident.AssignedTo.Value, string.Empty),
            incident.AssignedAt,
            comments,
            timeline,
            attachments,
            incident.CreatedBy.Value,
            enrichment.UserEmails.GetValueOrDefault(incident.CreatedBy.Value, string.Empty),
            incident.CreatedAt,
            incident.UpdatedAt);
    }
}

/// <summary>
/// Adjunto proyectado en el detalle (spec 008, US-3): metadatos — id, nombre SANEADO, content-type
/// canónico de la allowlist D3, tamaño, uploader con email por join en lectura (D8: dato interno
/// del tenant; id huérfano → cadena vacía) y fecha de creación. SIN la clave de storage (D4:
/// opaca; la descarga usa la ruta propia <c>GET /api/v1/attachments/{key}</c> — la clave jamás
/// se expone en el listado del detalle). El incidente propietario es el propio detalle (la
/// entidad hija no lo porta: la relación la fija la raíz).
/// </summary>
public sealed record AttachmentItem(
    Guid Id,
    string FileName,
    string ContentType,
    long SizeBytes,
    Guid UploadedBy,
    string UploadedByEmail,
    DateTimeOffset CreatedAt)
{
    internal static AttachmentItem From(Attachment attachment, IncidentEnrichment enrichment) => new(
        attachment.Id.Value,
        attachment.FileName.Value,
        attachment.ContentType.Value,
        attachment.SizeBytes,
        attachment.UploadedBy.Value,
        enrichment.UserEmails.GetValueOrDefault(attachment.UploadedBy.Value, string.Empty),
        attachment.CreatedAt);
}

/// <summary>
/// Comentario de la conversación proyectado en el detalle (spec 007 US-3/US-4): cuerpo en texto
/// (Markdown almacenado, render texto-plano en presentación — D2), marca interna (ya filtrada
/// para callers sin permiso, D9) y email del autor por join en lectura (D8: dato interno del
/// tenant; id huérfano → cadena vacía).
/// </summary>
public sealed record IncidentCommentItem(
    Guid Id,
    Guid AuthorId,
    string AuthorEmail,
    string Body,
    bool IsInternal,
    DateTimeOffset CreatedAt)
{
    internal static IncidentCommentItem From(IncidentComment comment, IncidentEnrichment enrichment) => new(
        comment.Id.Value,
        comment.AuthorId.Value,
        enrichment.UserEmails.GetValueOrDefault(comment.AuthorId.Value, string.Empty),
        comment.Body.Value,
        comment.IsInternal,
        comment.CreatedAt);
}

/// <summary>
/// Página del listado US-2: <c>{items, page, page-size}</c> + total del tenant (la Api lo emite
/// como cabecera <c>X-Total-Count</c>; convención del roadmap §4).
/// </summary>
public sealed record IncidentPage(
    IReadOnlyList<IncidentListItem> Items,
    int Page,
    int PageSize,
    int Total);
