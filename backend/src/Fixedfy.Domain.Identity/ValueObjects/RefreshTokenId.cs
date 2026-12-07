using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

public sealed class RefreshTokenId : ValueObject
{
    public Guid Value { get; }

    private RefreshTokenId(Guid value) => Value = value;

    public static RefreshTokenId Create() => new(Guid.NewGuid());
    public static RefreshTokenId From(Guid value) => new(value);
    public static implicit operator Guid(RefreshTokenId id) => id.Value;
    public static implicit operator RefreshTokenId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
