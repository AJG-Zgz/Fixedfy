using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Identificador de la entidad hija <c>RecoveryCode</c> (spec 004, §3). Patrón idéntico a
/// <see cref="UserId"/>/<see cref="MembershipId"/>.
/// </summary>
public sealed class RecoveryCodeId : ValueObject
{
    public Guid Value { get; }

    private RecoveryCodeId(Guid value) => Value = value;

    public static RecoveryCodeId Create() => new(Guid.NewGuid());
    public static RecoveryCodeId From(Guid value) => new(value);
    public static implicit operator Guid(RecoveryCodeId id) => id.Value;
    public static implicit operator RecoveryCodeId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
