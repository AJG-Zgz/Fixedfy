using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Identificador de la entidad hija <c>IncidentComment</c> (spec 007 §3). Patrón idéntico a
/// <see cref="IncidentId"/>: Guid inmutable + igualdad por componente. Lo genera la raíz
/// <c>Incident</c> en el momento de crear el comentario (las hijas solo existen vía raíz,
/// AGENTS §2).
/// </summary>
public sealed class IncidentCommentId : ValueObject
{
    public Guid Value { get; }

    private IncidentCommentId(Guid value) => Value = value;

    public static IncidentCommentId Create() => new(Guid.NewGuid());
    public static IncidentCommentId From(Guid value) => new(value);
    public static implicit operator Guid(IncidentCommentId id) => id.Value;
    public static implicit operator IncidentCommentId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
