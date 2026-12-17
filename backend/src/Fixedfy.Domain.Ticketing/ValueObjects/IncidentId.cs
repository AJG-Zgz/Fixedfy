using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Identificador de la raíz <c>Incident</c> (spec 006, §3). Patrón idéntico a los VOs de
/// identidad de 005 (<see cref="CategoryId"/>: Guid inmutable + igualdad por componente).
/// </summary>
public sealed class IncidentId : ValueObject
{
    public Guid Value { get; }

    private IncidentId(Guid value) => Value = value;

    public static IncidentId Create() => new(Guid.NewGuid());
    public static IncidentId From(Guid value) => new(value);
    public static implicit operator Guid(IncidentId id) => id.Value;
    public static implicit operator IncidentId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
