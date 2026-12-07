using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;

namespace Fixedfy.Domain.Identity.ValueObjects;

public sealed class PasswordHash : ValueObject
{
    public string Value { get; }

    private PasswordHash(string value) => Value = value;

    public static PasswordHash CreateFromHash(string hash) => new(hash);

    public bool Verify(string password, IPasswordHasher hasher) => hasher.Verify(password, Value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => "[PROTECTED]";
}