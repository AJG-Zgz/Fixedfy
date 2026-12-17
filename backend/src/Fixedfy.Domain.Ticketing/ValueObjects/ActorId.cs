using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Identificador opaco del actor (usuario) que opera sobre una incidencia (spec 006, §3).
/// Domain.Ticketing no referencia a Identity (prohibición §3): el Guid llega desde
/// Application (claim <c>sub</c> del JWT) y aquí se trata como dato sin semántica de
/// usuario — misma decisión de desacoplamiento de 005. No expone <c>Create()</c> porque
/// Ticketing no genera ids de usuario, solo los consume. La validación de existencia y
/// membership del actor es de Application (003).
/// </summary>
public sealed class ActorId : ValueObject
{
    public Guid Value { get; }

    private ActorId(Guid value) => Value = value;

    public static ActorId From(Guid value) => new(value);
    public static implicit operator Guid(ActorId id) => id.Value;
    public static implicit operator ActorId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
