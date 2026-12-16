using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Raíz del agregado <c>Category</c> (spec 005, §3, D2). Sin entidades hijas: toda mutación pasa
/// por los métodos de la raíz. No existe borrado físico (D2): la única "eliminación" es
/// <see cref="Deactivate"/>; renombrar o editar una entrada inactiva está permitido (regla 1).
/// La unicidad de <see cref="NameKey"/> por tenant la arbitra el índice único de BD y la
/// validación optimista de Application contra el repo (regla 2); el límite de 200 entradas por
/// tipo lo evalúa Application vía <see cref="TaxonomyRules"/> antes de crear (regla 3).
/// </summary>
public sealed class Category : AggregateRoot<CategoryId>
{
    public OrganizationId OrganizationId { get; private set; } = null!;

    public TaxonomyName Name { get; private set; } = null!;

    /// <summary>Opcional (D2): <c>null</c> cuando no se definió; se omite del cuerpo del contrato.</summary>
    public TaxonomyDescription? Description { get; private set; }

    /// <summary>
    /// Forma normalizada de <see cref="Name"/> usada para la unicidad por tenant. Se recalcula
    /// en cada renombrado; se expone para persistencia (índice único <c>(OrganizationId, NameKey)</c>).
    /// </summary>
    public string NameKey { get; private set; } = null!;

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    private Category() { } // EF Core

    private Category(CategoryId id, OrganizationId organizationId, TaxonomyName name, TaxonomyDescription? description, IDateTimeProvider clock)
        : base(id)
    {
        OrganizationId = organizationId;
        Name = name;
        NameKey = name.NameKey;
        Description = description;
        IsActive = true;
        CreatedAt = clock.UtcNow;
    }

    /// <summary>
    /// Crea la categoría activa (usada por el Admin y también por la semilla perezosa D3, que
    /// no emite evento propio). La unicidad de nombre la valida ANTES Application contra el
    /// repo (índice único BD); aquí solo se validan invariantes de forma.
    /// </summary>
    public static Result<Category> Create(OrganizationId organizationId, string name, string? description, IDateTimeProvider clock)
    {
        var nameResult = TaxonomyName.Create(name);
        if (nameResult.IsFailure)
            return Result.Failure<Category>(new Error("Category.InvalidName", nameResult.Error.Description));

        var descriptionResult = TaxonomyDescription.CreateOptional(description);
        if (descriptionResult.IsFailure)
            return Result.Failure<Category>(new Error("Category.InvalidDescription", descriptionResult.Error.Description));

        var category = new Category(CategoryId.Create(), organizationId, nameResult.Value, descriptionResult.Value, clock);
        category.AddDomainEvent(new CategoryCreated(category.Id, organizationId, clock.UtcNow));
        return Result.Success(category);
    }

    /// <summary>
    /// Renombra la categoría (válido también en inactivas, regla 1) recalculando
    /// <see cref="NameKey"/>; Application revalida unicidad tras el renombrado (US-4 → 409).
    /// </summary>
    public Result Rename(string name, IDateTimeProvider clock)
    {
        var nameResult = TaxonomyName.Create(name);
        if (nameResult.IsFailure)
            return Result.Failure(new Error("Category.InvalidName", nameResult.Error.Description));

        Name = nameResult.Value;
        NameKey = nameResult.Value.NameKey;
        Touch(clock);
        AddDomainEvent(new CategoryUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>Fija o limpia (<c>null</c> / vacío) la descripción opcional.</summary>
    public Result SetDescription(string? description, IDateTimeProvider clock)
    {
        var descriptionResult = TaxonomyDescription.CreateOptional(description);
        if (descriptionResult.IsFailure)
            return Result.Failure(new Error("Category.InvalidDescription", descriptionResult.Error.Description));

        Description = descriptionResult.Value;
        Touch(clock);
        AddDomainEvent(new CategoryUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>
    /// "Eliminación" lógica (D2): nada se borra. Idempotente: desactivar una categoría ya
    /// inactiva es no-op sin evento ni <c>UpdatedAt</c>.
    /// </summary>
    public Result Deactivate(IDateTimeProvider clock)
    {
        if (!IsActive)
            return Result.Success();

        IsActive = false;
        Touch(clock);
        AddDomainEvent(new CategoryUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    /// <summary>Vuelve a activar una categoría inactiva. Idempotente (no-op si ya activa).</summary>
    public Result Reactivate(IDateTimeProvider clock)
    {
        if (IsActive)
            return Result.Success();

        IsActive = true;
        Touch(clock);
        AddDomainEvent(new CategoryUpdated(Id, OrganizationId, clock.UtcNow));
        return Result.Success();
    }

    private void Touch(IDateTimeProvider clock) => UpdatedAt = clock.UtcNow;
}
