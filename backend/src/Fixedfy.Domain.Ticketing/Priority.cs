using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Raíz del agregado <c>Priority</c> (spec 005, §3, D2). Sin entidades hijas; misma política de
/// <see cref="Category"/>: sin borrado físico, unicidad por <c>NameKey</c> arbitrada en
/// Application/BD, límite de 200 en <see cref="TaxonomyRules"/>. Añade <c>SortOrder</c>
/// (1..100), base del orden de presentación; los empates los rompe la consulta por
/// <c>NameKey</c> (US-2).
/// </summary>
public sealed class Priority : AggregateRoot<PriorityId>
{
    public OrganizationId OrganizationId { get; private set; } = null!;

    public TaxonomyName Name { get; private set; } = null!;

    /// <summary>Forma normalizada de <see cref="Name"/> para la unicidad por tenant (índice único).</summary>
    public string NameKey { get; private set; } = null!;

    public SortOrder SortOrder { get; private set; } = null!;

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    private Priority() { } // EF Core

    private Priority(PriorityId id, OrganizationId organizationId, TaxonomyName name, SortOrder sortOrder, IDateTimeProvider clock)
        : base(id)
    {
        OrganizationId = organizationId;
        Name = name;
        NameKey = name.NameKey;
        SortOrder = sortOrder;
        IsActive = true;
        CreatedAt = clock.UtcNow;
    }

    /// <summary>Crea la prioridad activa (Admin y semilla perezosa D3).</summary>
    public static Result<Priority> Create(OrganizationId organizationId, string name, int sortOrder, IDateTimeProvider clock)
    {
        var nameResult = TaxonomyName.Create(name);
        if (nameResult.IsFailure)
            return Result.Failure<Priority>(new Error("Priority.InvalidName", nameResult.Error.Description));

        var sortOrderResult = SortOrder.Create(sortOrder);
        if (sortOrderResult.IsFailure)
            return Result.Failure<Priority>(new Error("Priority.InvalidSortOrder", sortOrderResult.Error.Description));

        var priority = new Priority(PriorityId.Create(), organizationId, nameResult.Value, sortOrderResult.Value, clock);
        priority.AddDomainEvent(new PriorityCreated(priority.Id, organizationId, clock.UtcNow));
        return Result.Success(priority);
    }

    /// <summary>Renombra la prioridad (válido también en inactivas, regla 1) recalculando <see cref="NameKey"/>.</summary>
    public Result Rename(string name, IDateTimeProvider clock)
    {
        var nameResult = TaxonomyName.Create(name);
        if (nameResult.IsFailure)
            return Result.Failure(new Error("Priority.InvalidName", nameResult.Error.Description));

        Name = nameResult.Value;
        NameKey = nameResult.Value.NameKey;
        Touch(clock);
        AddDomainEvent(new PriorityUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>Cambia el orden de presentación (invariante 1..100 del VO).</summary>
    public Result SetSortOrder(int sortOrder, IDateTimeProvider clock)
    {
        var sortOrderResult = SortOrder.Create(sortOrder);
        if (sortOrderResult.IsFailure)
            return Result.Failure(new Error("Priority.InvalidSortOrder", sortOrderResult.Error.Description));

        SortOrder = sortOrderResult.Value;
        Touch(clock);
        AddDomainEvent(new PriorityUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>"Eliminación" lógica (D2). Idempotente (no-op si ya inactiva).</summary>
    public Result Deactivate(IDateTimeProvider clock)
    {
        if (!IsActive)
            return Result.Success();

        IsActive = false;
        Touch(clock);
        AddDomainEvent(new PriorityUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>Vuelve a activar una prioridad inactiva. Idempotente (no-op si ya activa).</summary>
    public Result Reactivate(IDateTimeProvider clock)
    {
        if (IsActive)
            return Result.Success();

        IsActive = true;
        Touch(clock);
        AddDomainEvent(new PriorityUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    private void Touch(IDateTimeProvider clock) => UpdatedAt = clock.UtcNow;
}
