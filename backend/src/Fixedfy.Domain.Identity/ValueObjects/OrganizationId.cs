using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Identificador de la raíz <c>Organization</c> (spec 003). Patrón idéntico a <see cref="UserId"/>.
/// </summary>
public sealed class OrganizationId : ValueObject
{
    public Guid Value { get; }

    private OrganizationId(Guid value) => Value = value;

    public static OrganizationId Create() => new(Guid.NewGuid());
    public static OrganizationId From(Guid value) => new(value);
    public static implicit operator Guid(OrganizationId id) => id.Value;
    public static implicit operator OrganizationId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
