using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Identificador de la entidad hija <c>Attachment</c> (spec 008 §3). Patrón idéntico a
/// <see cref="IncidentCommentId"/> (007): Guid inmutable + igualdad por componente. Lo
/// genera la raíz <c>Incident</c> en el momento de crear el adjunto (las hijas solo existen
/// vía raíz, AGENTS §2).
/// </summary>
public sealed class AttachmentId : ValueObject
{
    public Guid Value { get; }

    private AttachmentId(Guid value) => Value = value;

    public static AttachmentId Create() => new(Guid.NewGuid());
    public static AttachmentId From(Guid value) => new(value);
    public static implicit operator Guid(AttachmentId id) => id.Value;
    public static implicit operator AttachmentId(Guid value) => From(value);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}
