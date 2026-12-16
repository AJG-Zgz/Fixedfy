using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Identificador de la raíz <c>Priority</c> (spec 005, §3). Patrón idéntico a <see cref="CategoryId"/>.
/// </summary>
public sealed class PriorityId : ValueObject
{
    public Guid Value { get; }

    private PriorityId(Guid value) => Value = value;

    public static PriorityId Create() => new(Guid.NewGuid());
    public static PriorityId From(Guid value) => new(value);
    public static implicit operator Guid(PriorityId id) => id.Value;
    public static implicit operator PriorityId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
