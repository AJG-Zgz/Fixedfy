using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Cuerpo de un comentario de incidencia (spec 007 §3): 1–5.000 caracteres tras recortar.
/// Markdown almacenado tal cual (D2 de 007: render como texto plano en UI/móvil, igual que
/// la descripción de 006); la sanitización de presentación nunca vive en este VO.
/// FluentValidation de Application replica los límites para el 400 del endpoint; aquí se
/// revalidan como invariante del agregado (la raíz propaga el error de este VO en
/// <c>Incident.AddComment</c>).
/// </summary>
public sealed class CommentBody : ValueObject
{
    public const int MinLength = 1;
    public const int MaxLength = 5_000;

    /// <summary>Cuerpo ya recortado, tal como se almacena.</summary>
    public string Value { get; }

    private CommentBody(string value) => Value = value;

    public static Result<CommentBody> Create(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return Result.Failure<CommentBody>(new Error("CommentBody.Empty", "Comment body is required"));

        var trimmed = body.Trim();

        if (trimmed.Length > MaxLength)
            return Result.Failure<CommentBody>(new Error("CommentBody.TooLong", $"Comment body cannot exceed {MaxLength} characters"));

        return Result.Success(new CommentBody(trimmed));
    }

    public static implicit operator string(CommentBody body) => body.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
