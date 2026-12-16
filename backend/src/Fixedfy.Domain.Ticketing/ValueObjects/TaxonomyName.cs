using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Nombre de una entrada de taxonomía (categoría o prioridad; spec 005, §3, D2): 1–100
/// caracteres tras recortar. Expone <see cref="NameKey"/>, la forma normalizada
/// (trim + mayúsculas con cultura invariante) con la que Application y el índice único de BD
/// arbitrán la unicidad por tenant — comparación independiente de mayúsculas/espacios sin
/// depender de collations del motor (dual-BD, decisión D2).
/// </summary>
public sealed class TaxonomyName : ValueObject
{
    public const int MinLength = 1;
    public const int MaxLength = 100;

    /// <summary>Nombre ya recortado, tal como se presenta en UI/API.</summary>
    public string Value { get; }

    /// <summary>Forma normalizada de comparación (persistida junto al nombre para el índice único).</summary>
    public string NameKey { get; }

    private TaxonomyName(string value)
    {
        Value = value;
        NameKey = value.ToUpperInvariant();
    }

    public static Result<TaxonomyName> Create(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure<TaxonomyName>(new Error("TaxonomyName.Empty", "Name is required"));

        var trimmed = name.Trim();

        if (trimmed.Length > MaxLength)
            return Result.Failure<TaxonomyName>(new Error("TaxonomyName.TooLong", $"Name cannot exceed {MaxLength} characters"));

        return Result.Success(new TaxonomyName(trimmed));
    }

    public static implicit operator string(TaxonomyName name) => name.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
