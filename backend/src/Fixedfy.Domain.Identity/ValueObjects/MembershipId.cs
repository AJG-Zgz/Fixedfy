using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Identificador de la entidad hija <c>Membership</c> (spec 003). Patrón idéntico a <see cref="UserId"/>.
/// </summary>
public sealed class MembershipId : ValueObject
{
    public Guid Value { get; }

    private MembershipId(Guid value) => Value = value;

    public static MembershipId Create() => new(Guid.NewGuid());
    public static MembershipId From(Guid value) => new(value);
    public static implicit operator Guid(MembershipId id) => id.Value;
    public static implicit operator MembershipId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
