using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Notification.ValueObjects;

/// <summary>
/// Identificador del usuario DESTINATARIO de una notificación (spec 009, §5). Guid opaco:
/// Domain.Notification no referencia a Identity (desacoplamiento igual que Ticketing, §3 D1) —
/// el Guid llega desde Application (claim <c>sub</c> del JWT en las lecturas, o el campo de
/// actor/asignado de los eventos de Ticketing en los consumidores). Aquí es dato sin semántica
/// de usuario; la validación de existencia/membresía es de los contextos origen (003). El
/// EMAIL real del destinatario jamás vive en el agregado (sin PII, spec §6): lo resuelve la
/// entrega de email por join en T2.
/// </summary>
public sealed class UserId : ValueObject
{
    public Guid Value { get; }

    private UserId(Guid value) => Value = value;

    public static UserId From(Guid value) => new(value);
    public static implicit operator Guid(UserId id) => id.Value;
    public static implicit operator UserId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
