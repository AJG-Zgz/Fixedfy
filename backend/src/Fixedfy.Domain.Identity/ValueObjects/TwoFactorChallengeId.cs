using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

/// <summary>
/// Identificador de la entidad hija <c>TwoFactorChallenge</c> (spec 004, §3). Patrón idéntico a
/// <see cref="UserId"/>/<see cref="MembershipId"/>.
/// </summary>
public sealed class TwoFactorChallengeId : ValueObject
{
    public Guid Value { get; }

    private TwoFactorChallengeId(Guid value) => Value = value;

    public static TwoFactorChallengeId Create() => new(Guid.NewGuid());
    public static TwoFactorChallengeId From(Guid value) => new(value);
    public static implicit operator Guid(TwoFactorChallengeId id) => id.Value;
    public static implicit operator TwoFactorChallengeId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
