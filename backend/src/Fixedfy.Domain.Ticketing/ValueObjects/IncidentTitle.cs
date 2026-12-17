using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Título de una incidencia (spec 006, §3): 1–150 caracteres tras recortar. Solo forma:
/// FluentValidation de Application replica los límites para el 400 del endpoint, y el
/// Domain los revalida aquí como invariante del agregado.
/// </summary>
public sealed class IncidentTitle : ValueObject
{
    public const int MinLength = 1;
    public const int MaxLength = 150;

    /// <summary>Título ya recortado, tal como se presenta en UI/API.</summary>
    public string Value { get; }

    private IncidentTitle(string value) => Value = value;

    public static Result<IncidentTitle> Create(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return Result.Failure<IncidentTitle>(new Error("IncidentTitle.Empty", "Title is required"));

        var trimmed = title.Trim();

        if (trimmed.Length > MaxLength)
            return Result.Failure<IncidentTitle>(new Error("IncidentTitle.TooLong", $"Title cannot exceed {MaxLength} characters"));

        return Result.Success(new IncidentTitle(trimmed));
    }

    public static implicit operator string(IncidentTitle title) => title.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
