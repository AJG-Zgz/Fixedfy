using Fixedfy.Domain.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing.Events;

/// <summary>
/// Evento de creación de una incidencia (spec 006, §3). Patrón de
/// <c>TicketingDomainEvents.cs</c> de 005: record con <c>OccurredAt</c> inyectable para
/// tests. Se emite en 006; sus consumidores llegan con 009 (Notification). Payload mínimo
/// (ids + título + taxonomía + actor): sin PII más allá del Guid opaco del actor (D8 —
/// el email del creador se resuelve por join en las lecturas de Api, nunca viaja en el
/// evento); el diff de auditoría lo arma Application con el estado antes/después.
/// </summary>
public sealed record IncidentCreated(
    IncidentId IncidentId,
    OrganizationId OrganizationId,
    Reference Reference,
    IncidentTitle Title,
    CategoryId CategoryId,
    PriorityId PriorityId,
    ActorId ActorId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}
