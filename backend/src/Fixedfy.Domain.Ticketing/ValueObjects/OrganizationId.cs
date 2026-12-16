using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Identificador de la organización propietaria de una entrada de taxonomía (spec 005, §3).
/// <b>Vivo en Ticketing</b> porque el contexto Ticketing no referencia a Identity (§3, D1:
/// "Ticketing no referencia Identity"): Application materializa el tenant desde
/// <c>ITenantContext</c> (puerto de Application) y pasa el Guid aquí. La igualdad con el VO
/// homónimo de Identity se hace por valor Guid en las capas superiores (misma decisión de
/// desacoplamiento del plan 005, §1).
/// </summary>
public sealed class OrganizationId : ValueObject
{
    public Guid Value { get; }

    private OrganizationId(Guid value) => Value = value;

    public static OrganizationId From(Guid value) => new(value);
    public static implicit operator Guid(OrganizationId id) => id.Value;
    public static implicit operator OrganizationId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
