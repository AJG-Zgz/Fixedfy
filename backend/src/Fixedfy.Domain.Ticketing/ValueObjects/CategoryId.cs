using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Identificador de la raíz <c>Category</c> (spec 005, §3). Patrón idéntico a los VOs de
/// identidad de 003 (Guid inmutable + igualdad por componente).
/// </summary>
public sealed class CategoryId : ValueObject
{
    public Guid Value { get; }

    private CategoryId(Guid value) => Value = value;

    public static CategoryId Create() => new(Guid.NewGuid());
    public static CategoryId From(Guid value) => new(value);
    public static implicit operator Guid(CategoryId id) => id.Value;
    public static implicit operator CategoryId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
