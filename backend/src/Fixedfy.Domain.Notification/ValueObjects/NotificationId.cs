using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Notification.ValueObjects;

/// <summary>
/// Identificador de la raíz <see cref="Notification"/> (spec 009, §5). Patrón idéntico a
/// <c>IncidentId</c> de 006: Guid inmutable con igualdad por componente. <see cref="Create"/>
/// lo genera Notification (es el propietario del ciclo de vida de sus filas); los tests
/// usan <see cref="From"/> para ids deterministas.
/// </summary>
public sealed class NotificationId : ValueObject
{
    public Guid Value { get; }

    private NotificationId(Guid value) => Value = value;

    public static NotificationId Create() => new(Guid.NewGuid());
    public static NotificationId From(Guid value) => new(value);
    public static implicit operator Guid(NotificationId id) => id.Value;
    public static implicit operator NotificationId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
