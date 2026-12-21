namespace Fixedfy.Api.Contracts;

/// <summary>
/// Cuerpo de <c>POST /api/v1/incidents</c> (spec 006 US-1; permiso <c>Incident:Create</c>).
/// Nullable a propósito: un JSON incompleto produce <c>400 ValidationFailed</c>, no un fallo de
/// enlace. La validez de la taxonomía (existente/activa/del propio tenant, D6) la aplica
/// Application → <c>422 InvalidCategory</c>/<c>InvalidPriority</c>; la cuota, <c>IQuotaGuard</c>.
/// </summary>
public sealed record CreateIncidentRequest(
    string? Title,
    string? Description,
    Guid? CategoryId,
    Guid? PriorityId);

/// <summary>
/// Cuerpo completo de <c>GET /api/v1/incidents/{id}</c> (US-3) y del <c>201 Created</c> de
/// <c>POST /api/v1/incidents</c> (US-1): la descripción Markdown CRUDA (D2 — el render seguro
/// texto-plano es de presentación, deuda de 011). Los nombres de taxonomía y el email del creador
/// llegan enriquecidos por <c>IIncidentReadEnricher</c> (join en lectura, D6/D8); un dato huérfano
/// (id no resuelto dentro del tenant) se muestra como cadena vacía, nunca cross-tenant. Kebab-case
/// del <see cref="Setup.JsonSetup"/> global: <c>category-id</c>, <c>created-by-email</c>, …
/// <c>updated-at</c> solo existe en el detalle (la lista lo excluye por contrato, US-2).
/// </summary>
public sealed record IncidentResponse(
    Guid Id,
    string Reference,
    string Title,
    string Description,
    string Status,
    Guid CategoryId,
    string CategoryName,
    Guid PriorityId,
    string PriorityName,
    Guid CreatedBy,
    string CreatedByEmail,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

/// <summary>
/// Item de la lista del board compartido (US-2 de 006, D3): SIN descripción (el Markdown solo se
/// expone en el detalle — contrato estructural de US-2). NUEVO en 007 (modificación NO breaking,
/// spec §5): <c>assigned-to</c> (id, null sin asignar) y <c>assigned-to-email</c> (email del
/// asignado resuelto por join en lectura, D8; cadena vacía sin asignar o con id huérfano).
/// </summary>
public sealed record IncidentListItemResponse(
    Guid Id,
    string Reference,
    string Title,
    string Status,
    Guid CategoryId,
    string CategoryName,
    Guid PriorityId,
    string PriorityName,
    Guid CreatedBy,
    string CreatedByEmail,
    DateTimeOffset CreatedAt,
    Guid? AssignedTo,
    string AssignedToEmail);

/// <summary>
/// Cuerpo de <c>POST /api/v1/incidents/{id}/transition</c> (spec 007 US-1): el estado destino en
/// kebab-case EXACTO (<c>open|in-progress|resolved|closed</c>; el parseo de
/// <c>IncidentStatusParser</c> es ordinal y fail-closed — PascalCase no parsea). Un valor
/// desconocido produce <c>400</c> (validador FluentValidation → ValidationFailed; defensivo
/// <c>InvalidTargetStatus</c>).
/// </summary>
public sealed record TransitionIncidentRequest(string? To);

/// <summary>
/// Cuerpo de <c>POST /api/v1/incidents/{id}/assign</c> (spec 007 US-2): XOR obligatorio —
/// exactamente UNO de <c>assignee-id</c> (manual) o <c>auto</c> (round-robin D3). La regla la
/// aplica el validador del comando en Application (mutuamente excluyentes → 400 ValidationFailed).
/// </summary>
public sealed record AssignIncidentRequest(Guid? AssigneeId, bool? Auto);

/// <summary>
/// Cuerpo de <c>POST /api/v1/incidents/{id}/comments</c> (spec 007 US-3): <c>body</c> obligatorio
/// (1..5.000 tras recortar, texto plano) y <c>is-internal</c> opcional (false si ausente — un
/// comentario sin marca es SIEMPRE público; marcarlo interno exige
/// <c>Incident:CommentInternal</c> → sin él 403, D9).
/// </summary>
public sealed record AddIncidentCommentRequest(string? Body, bool? IsInternal);

/// <summary>
/// Cuerpo 200 de <c>POST /api/v1/incidents/{id}/transition</c> y <c>POST /{id}/assign</c> (spec
/// 007 US-1/US-2): la incidencia YA mutada (nuevo estado / asignación), compuesta por la Api con
/// el enriquecimiento habitual (nombres de taxonomía + email del creador). GANA los campos del
/// ciclo de vida (<c>assigned-to</c>/<c>assigned-at</c>) y NO lleva <c>comments</c>/<c>timeline</c>:
/// la conversación y el historial se leen del DETALLE (GET /{id}), que es la lectura canónica
/// tras una mutación.
/// </summary>
public sealed record IncidentStateResponse(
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
    DateTimeOffset? AssignedAt,
    Guid CreatedBy,
    string CreatedByEmail,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

/// <summary>
/// Comentario de la conversación proyectado en el DETALLE (spec 007 US-3/US-4): cuerpo en texto
/// (Markdown almacenado, render texto-plano en presentación — D2), marca interna (YA filtrada
/// para callers sin <c>Incident:CommentInternal</c> — D9: el elemento simplemente no aparece) y
/// email del autor por join en lectura (id huérfano → cadena vacía, nunca cross-tenant).
/// </summary>
public sealed record IncidentCommentItemResponse(
    Guid Id,
    Guid AuthorId,
    string AuthorEmail,
    string Body,
    bool IsInternal,
    DateTimeOffset CreatedAt);

/// <summary>
/// Entrada del timeline del detalle (spec 007 US-4/D4): <c>{at, action, actor-email, summary}</c>
/// — proyección READ-ONLY del AuditLog (≤50, DESC) que la Api NO compone (llega lista desde
/// Application); el <c>summary</c> estructurado se genera en la proyección SIN PII más allá del
/// email del actor (dato interno del tenant, D8) y SIN el cuerpo de los comentarios.
/// </summary>
public sealed record IncidentTimelineEntryResponse(
    DateTimeOffset At,
    string Action,
    string ActorEmail,
    string Summary);

/// <summary>
/// Cuerpo 200 de <c>GET /api/v1/incidents/{id}</c> (US-3 de 006 extendido por 007, US-4 y por 008
/// US-3): cuerpo completo CON descripción Markdown cruda (D2) + el ciclo de vida nuevo
/// (<c>assigned-to</c>/<c>assigned-to-email</c>/<c>assigned-at</c>), la conversación
/// (<c>comments</c>, internos filtrados por permiso en Application — D9 en lectura, sin oráculo),
/// el <c>timeline</c> (proyección del AuditLog, D4) y, NUEVO en 008, los <c>attachments</c>
/// (metadatos DESC por creación con email del uploader, D8). El email del asignado (T4c, NO
/// breaking) es <c>null</c> sin asignar y cadena vacía si el id no se resuelve dentro del tenant
/// (mismo patrón de join que la lista, D8). Los adjuntos NO exponen la clave de storage (D4: la
/// descarga va por <c>GET /api/v1/attachments/{key}</c>).
/// </summary>
public sealed record IncidentDetailResponse(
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
    IReadOnlyList<IncidentCommentItemResponse> Comments,
    IReadOnlyList<IncidentTimelineEntryResponse> Timeline,
    IReadOnlyList<AttachmentItemResponse> Attachments,
    Guid CreatedBy,
    string CreatedByEmail,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

/// <summary>
/// Cuerpo 201 de <c>POST /api/v1/incidents/{id}/comments</c> (spec 007 US-3): el comentario
/// creado (entidad hija devuelta por el comando). El email del autor NO viaja aquí: la Api lo
/// compone SOLO desde el enriquecimiento del agregado completo (y el comando devuelve la hija) —
/// el detalle (GET /{id}) es la lectura canónica con <c>author-email</c> resuelto por join.
/// </summary>
public sealed record IncidentCommentResponse(
    Guid Id,
    Guid IncidentId,
    Guid AuthorId,
    string Body,
    bool IsInternal,
    DateTimeOffset CreatedAt);

/// <summary>
/// Envoltorio de <c>GET /api/v1/incidents?page&amp;pageSize</c> (US-2): <c>{items, page,
/// page-size}</c>. El total del tenant NO va en el cuerpo: la Api lo emite como cabecera
/// <c>X-Total-Count</c> (convención del roadmap §4; patrón de 003/004).
/// </summary>
public sealed record IncidentListResponse(
    IReadOnlyList<IncidentListItemResponse> Items,
    int Page,
    int PageSize);
