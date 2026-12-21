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

/// <summary>
/// Evento de transición de estado (spec 007, D10; semilla de 009 — Notification). Emite la
/// raíz en cada <c>Incident.TransitionTo</c> exitoso, con el estado de origen y destino como
/// VOs. Payload mínimo (ids + estados + actor): sin PII (el Guid del actor es opaco; el
/// email se resuelve por join en las lecturas de Api, y el diff de auditoría lo arma
/// Application con el estado antes/después — D4: el timeline es proyección del AuditLog).
/// </summary>
public sealed record IncidentStateChanged(
    IncidentId IncidentId,
    OrganizationId OrganizationId,
    IncidentStatus From,
    IncidentStatus To,
    ActorId ActorId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>
/// Evento de asignación (spec 007, D10). Emite la raíz en cada <c>Incident.Assign</c>
/// exitoso, con el actor que asigna y el asignado (manual o round-robin). Sin PII.
/// </summary>
public sealed record IncidentAssigned(
    IncidentId IncidentId,
    OrganizationId OrganizationId,
    ActorId ActorId,
    ActorId AssigneeId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>
/// Evento de comentario (spec 007, D10). Emite la raíz en cada <c>Incident.AddComment</c>
/// exitoso. NO incluye el cuerpo (sin PII: ni el evento ni el diff de auditoría lo llevan —
/// solo la marca interna, que condiciona la visibilidad en lectura, D9).
/// </summary>
public sealed record IncidentCommented(
    IncidentId IncidentId,
    OrganizationId OrganizationId,
    IncidentCommentId CommentId,
    ActorId AuthorId,
    bool IsInternal,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}

/// <summary>
/// Evento de adjunto añadido (spec 008, D9; semilla de 009 — Notification). Emite la raíz
/// en cada <c>Incident.AddAttachment</c> exitoso. Payload mínimo (ids + tamaño + actor):
/// SIN el nombre del fichero ni el content-type (sin PII ni superficie de auditoría con
/// datos del contenido — el diff de auditoría de Application lleva el identificador y el
/// tamaño, nunca el contenido).
/// </summary>
public sealed record IncidentAttachmentAdded(
    IncidentId IncidentId,
    OrganizationId OrganizationId,
    AttachmentId AttachmentId,
    long SizeBytes,
    ActorId ActorId,
    DateTimeOffset OccurredAt = default) : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt == default ? DateTimeOffset.UtcNow : OccurredAt;
}
