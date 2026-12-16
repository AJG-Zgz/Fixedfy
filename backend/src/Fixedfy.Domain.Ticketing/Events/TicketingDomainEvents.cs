using Fixedfy.Domain.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing.Events;

/// <summary>
/// Eventos de dominio de la taxonomía Ticketing (spec 005, §3). Solo se emiten en 005: sus
/// consumidores llegan con 009 (Notification). Estilo de <c>TenancyDomainEvents.cs</c> de 003:
/// records con <c>OccurredAt</c> inyectable para tests. Payload mínimo (ids + organización,
/// sin PII — la taxonomía no contiene datos personales por diseño); el diff de auditoría lo
/// arma Application con el estado antes/después.
/// </summary>
public sealed record CategoryCreated(
    CategoryId CategoryId,
    OrganizationId OrganizationId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>Cualquier mutación de categoría posterior a su creación (renombrar, descripción, is-active).</summary>
public sealed record CategoryUpdated(
    CategoryId CategoryId,
    OrganizationId OrganizationId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

public sealed record PriorityCreated(
    PriorityId PriorityId,
    OrganizationId OrganizationId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>Cualquier mutación de prioridad posterior a su creación (renombrar, orden, is-active).</summary>
public sealed record PriorityUpdated(
    PriorityId PriorityId,
    OrganizationId OrganizationId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}
