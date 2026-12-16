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
/// Item de la lista del board compartido (US-2, D3): SIN descripción (el Markdown solo se expone
/// en el detalle — contrato estructural de US-2). Los campos son EXACTAMENTE los de la spec §5:
/// sin <c>sort-order</c> ni campos de taxonomía ajenos al incidente.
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
