using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Descripción opcional de una categoría (spec 005, §3): ≤500 caracteres tras recortar.
/// Vacía/espacios se normaliza a "sin descripción" (<c>null</c>), que es como se persiste y
/// como se omite del cuerpo kebab-case del contrato.
/// </summary>
public sealed class TaxonomyDescription : ValueObject
{
    public const int MaxLength = 500;

    public string Value { get; }

    private TaxonomyDescription(string value) => Value = value;

    /// <summary>
    /// Fábrica que admite la ausencia de descripción: <c>null</c>, vacío o solo espacios
    /// devuelven éxito con valor <c>null</c> (campo opcional, decisión D2).
    /// </summary>
    public static Result<TaxonomyDescription?> CreateOptional(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return Result.Success<TaxonomyDescription?>(null);

        var trimmed = description.Trim();

        if (trimmed.Length > MaxLength)
            return Result.Failure<TaxonomyDescription?>(new Error("TaxonomyDescription.TooLong", $"Description cannot exceed {MaxLength} characters"));

        return Result.Success<TaxonomyDescription?>(new TaxonomyDescription(trimmed));
    }

    public static implicit operator string(TaxonomyDescription description) => description.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
