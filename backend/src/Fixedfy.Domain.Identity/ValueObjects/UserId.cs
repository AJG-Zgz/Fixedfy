using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Identity.ValueObjects;

public sealed class UserId : ValueObject
{
    public Guid Value { get; }

    private UserId(Guid value) => Value = value;

    public static UserId Create() => new(Guid.NewGuid());
    public static UserId From(Guid value) => new(value);
    public static implicit operator Guid(UserId id) => id.Value;
    public static implicit operator UserId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}