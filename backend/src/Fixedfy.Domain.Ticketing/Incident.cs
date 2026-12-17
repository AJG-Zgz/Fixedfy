using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Raíz del agregado <c>Incident</c> (spec 006, §3). En 006 solo existe la creación: sin
/// mutaciones de estado ni asignación (transiciones y <c>assigned-to</c> llegan con 007).
/// La unicidad de <see cref="Reference"/> por tenant la arbitran el contador atómico de
/// Infrastructure y el índice único <c>(OrganizationId, Reference)</c> de BD (D1): Domain
/// solo valida la forma y genera la siguiente desde el contador con
/// <see cref="Reference.Next"/>. La validez de <see cref="CategoryId"/>/<see cref="PriorityId"/>
/// (existentes, activas y del propio tenant) la valida Application contra los repos de 005
/// (regla 3 — <c>InvalidCategory</c>/<c>InvalidPriority</c> sin oráculo); aquí solo se
/// comprueba la forma de los VOs de contenido.
/// </summary>
public sealed class Incident : AggregateRoot<IncidentId>
{
    public OrganizationId OrganizationId { get; private set; } = null!;

    public Reference Reference { get; private set; } = null!;

    public IncidentTitle Title { get; private set; } = null!;

    /// <summary>Descripción en Markdown libre (D2); se persiste tal cual, sin sanitizar.</summary>
    public IncidentDescription DescriptionMarkdown { get; private set; } = null!;

    /// <summary>Referencia a la categoría de la taxonomía 005 del propio tenant (validada en Application).</summary>
    public CategoryId CategoryId { get; private set; } = null!;

    /// <summary>Referencia a la prioridad de la taxonomía 005 del propio tenant (validada en Application).</summary>
    public PriorityId PriorityId { get; private set; } = null!;

    public IncidentStatus Status { get; private set; } = null!;

    /// <summary>Actor creador (Guid opaco; D8: el email se resuelve por join en lectura).</summary>
    public ActorId CreatedBy { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    private Incident() { } // EF Core

    private Incident(IncidentId id, OrganizationId organizationId, Reference reference, IncidentTitle title,
        IncidentDescription descriptionMarkdown, CategoryId categoryId, PriorityId priorityId,
        ActorId createdBy, IDateTimeProvider clock)
        : base(id)
    {
        OrganizationId = organizationId;
        Reference = reference;
        Title = title;
        DescriptionMarkdown = descriptionMarkdown;
        CategoryId = categoryId;
        PriorityId = priorityId;
        Status = IncidentStatus.Open; // regla 1: todo incidente nace Open (D5)
        CreatedBy = createdBy;
        CreatedAt = clock.UtcNow;
    }

    /// <summary>
    /// Crea la incidencia en estado <see cref="IncidentStatus.Open"/> y emite
    /// <see cref="IncidentCreated"/>. Solo invariantes de forma: la unicidad de referencia
    /// (contador atómico + índice único) y la validez de la taxonomía son de
    /// Application/Infrastructure (reglas 2 y 3). <paramref name="reference"/> llega ya
    /// generada por <see cref="Reference.Next"/> (Application puede pasar su
    /// <see cref="Reference.Value"/>); se revalida la forma como invariante del agregado.
    /// </summary>
    public static Result<Incident> Create(
        OrganizationId organizationId,
        string reference,
        string title,
        string descriptionMarkdown,
        CategoryId categoryId,
        PriorityId priorityId,
        ActorId actorId,
        IDateTimeProvider clock)
    {
        var referenceResult = Reference.Create(reference);
        if (referenceResult.IsFailure)
            return Result.Failure<Incident>(new Error("Incident.InvalidReference", referenceResult.Error.Description));

        var titleResult = IncidentTitle.Create(title);
        if (titleResult.IsFailure)
            return Result.Failure<Incident>(new Error("Incident.InvalidTitle", titleResult.Error.Description));

        var descriptionResult = IncidentDescription.Create(descriptionMarkdown);
        if (descriptionResult.IsFailure)
            return Result.Failure<Incident>(new Error("Incident.InvalidDescription", descriptionResult.Error.Description));

        var incident = new Incident(
            IncidentId.Create(),
            organizationId,
            referenceResult.Value,
            titleResult.Value,
            descriptionResult.Value,
            categoryId,
            priorityId,
            actorId,
            clock);

        incident.AddDomainEvent(new IncidentCreated(
            incident.Id,
            organizationId,
            incident.Reference,
            incident.Title,
            categoryId,
            priorityId,
            actorId,
            clock.UtcNow));

        return Result.Success(incident);
    }
}
