using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Notification.ValueObjects;

/// <summary>
/// Identificador de la organización propietaria de una notificación (spec 009, §5). Patrón
/// idéntico al <c>OrganizationId</c> de Ticketing: <b>vivo en Notification</b> porque este
/// contexto tampoco referencia a Identity (§3, D1) — Application materializa el tenant desde
/// <c>ITenantContext</c> (o desde el <c>OrganizationId</c> del evento de Ticketing, Guid
/// opaco) y pasa el Guid aquí. La igualdad con los VOs homónimos de los demás contextos se
/// hace por valor Guid en las capas superiores.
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
