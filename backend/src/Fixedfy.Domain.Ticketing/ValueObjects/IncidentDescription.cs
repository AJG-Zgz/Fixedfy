using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Descripción de una incidencia en Markdown libre (spec 006, §3, D2): 1–10.000 caracteres.
/// NO valida sintaxis Markdown (es contenido libre, se almacena tal cual) y no recorta
/// espacios: en Markdown el espacio inicial/final puede ser significativo. El render
/// seguro (texto plano en 006, Markdown sanitizado en 011) es responsabilidad de
/// presentación, nunca de este VO.
/// </summary>
public sealed class IncidentDescription : ValueObject
{
    public const int MinLength = 1;
    public const int MaxLength = 10_000;

    /// <summary>Markdown original sin transformar.</summary>
    public string Value { get; }

    private IncidentDescription(string value) => Value = value;

    public static Result<IncidentDescription> Create(string? descriptionMarkdown)
    {
        if (string.IsNullOrWhiteSpace(descriptionMarkdown))
            return Result.Failure<IncidentDescription>(new Error("IncidentDescription.Empty", "Description is required"));

        if (descriptionMarkdown.Length > MaxLength)
            return Result.Failure<IncidentDescription>(new Error("IncidentDescription.TooLong", $"Description cannot exceed {MaxLength} characters"));

        return Result.Success(new IncidentDescription(descriptionMarkdown));
    }

    public static implicit operator string(IncidentDescription description) => description.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
