using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Entidad hija de la raíz <c>Incident</c> (spec 007 §3): comentario de la conversación de
/// una incidencia, público o interno. SOLO puede crearse desde la raíz <see cref="Incident"/>
/// (constructor internal — AGENTS §2: las hijas solo vía raíz); no se expone ningún factory
/// público. Sin FK física (integridad lógica, patrón 006); el índice
/// <c>(OrganizationId, IncidentId, CreatedAt)</c> y la tabla los define Infrastructure en la
/// migración de 007. El cuerpo es <see cref="CommentBody"/> (Markdown almacenado, texto
/// plano en presentación).
/// </summary>
public sealed class IncidentComment : Entity<IncidentCommentId>
{
    /// <summary>Autor del comentario (Guid opaco; el email se resuelve por join en lectura, nunca viaja en el evento — D8/§10).</summary>
    public ActorId AuthorId { get; private set; } = null!;

    /// <summary>Cuerpo ya recortado, tal como se almacena.</summary>
    public CommentBody Body { get; private set; } = null!;

    /// <summary>
    /// Comentario interno: visible solo para Agent/Admin (D9); el filtrado en lectura
    /// (detalle y timeline) es responsabilidad de Api, nunca de Domain.
    /// </summary>
    public bool IsInternal { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private IncidentComment() { } // EF Core

    internal IncidentComment(ActorId authorId, CommentBody body, bool isInternal, IDateTimeProvider clock)
        : base(IncidentCommentId.Create())
    {
        AuthorId = authorId;
        Body = body;
        IsInternal = isInternal;
        CreatedAt = clock.UtcNow;
    }
}
