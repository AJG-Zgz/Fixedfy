using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Queries;

/// <summary>
/// Item de la lista del board compartido (spec 006, US-2, D3). SIN descripción: el Markdown solo
/// se expone en el detalle (US-3) — es el contrato estructural que la Api (T4) serializa
/// kebab-case. Los nombres de taxonomía y el email del creador llegan enriquecidos por
/// <see cref="Ports.IIncidentReadEnricher"/> (join en lectura, D6/D8); un id huérfano se muestra
/// como cadena vacía (nunca datos de otro tenant).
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
        incident.CreatedBy.Value,
        enrichment.UserEmails.GetValueOrDefault(incident.CreatedBy.Value, string.Empty),
        incident.CreatedAt);
}

/// <summary>
/// Detalle read-only de una incidencia (spec 006, US-3, D7): cuerpo completo CON
/// <c>Description</c> (Markdown crudo; el render seguro texto-plano es de presentación, D2) y el
/// mismo enriquecimiento que la lista.
/// </summary>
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
    Guid CreatedBy,
    string CreatedByEmail,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt)
{
    internal static IncidentDetail From(Incident incident, IncidentEnrichment enrichment) => new(
        incident.Id.Value,
        incident.Reference.Value,
        incident.Title.Value,
        incident.DescriptionMarkdown.Value,
        incident.Status.Value,
        incident.CategoryId.Value,
        enrichment.CategoryNames.GetValueOrDefault(incident.CategoryId.Value, string.Empty),
        incident.PriorityId.Value,
        enrichment.PriorityNames.GetValueOrDefault(incident.PriorityId.Value, string.Empty),
        incident.CreatedBy.Value,
        enrichment.UserEmails.GetValueOrDefault(incident.CreatedBy.Value, string.Empty),
        incident.CreatedAt,
        incident.UpdatedAt);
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
