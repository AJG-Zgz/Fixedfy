using System.Globalization;
using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Referencia humana de una incidencia, única por organización (spec 006, §3, D1):
/// prefijo literal <c>INC-</c> seguido de al menos 6 dígitos con crecimiento natural
/// (7+ dígitos válidos sin techo artificial más allá de <see cref="MaxDigits"/>). Se
/// normaliza a mayúsculas con cultura invariante. La unicidad <c>(OrganizationId,
/// Reference)</c> la arbitra el índice único de BD; Domain solo valida la forma.
/// </summary>
public sealed class Reference : ValueObject
{
    public const string Prefix = "INC-";
    public const int MinDigits = 6;
    /// <summary>
    /// Tope de dígitos razonable (10): <see cref="Next"/> rechaza contadores que generen
    /// referencias más largas. Con la tabla persistida (nvarchar ≤16, plan 006 §4) sobra margen.
    /// </summary>
    public const int MaxDigits = 10;
    /// <summary>Longitud máxima total: prefijo (4) + <see cref="MaxDigits"/> (10) = 14.</summary>
    public const int MaxLength = 14;

    /// <summary>Referencia ya normalizada (trim + mayúsculas), tal como se persiste y expone en API.</summary>
    public string Value { get; }

    private Reference(string value) => Value = value;

    /// <summary>
    /// Valida la forma <c>INC-NNNNNN</c> (≥<see cref="MinDigits"/> dígitos, ≤<see cref="MaxDigits"/>)
    /// y normaliza a mayúsculas. No comprueba unicidad (índice único de BD, D1).
    /// </summary>
    public static Result<Reference> Create(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return Result.Failure<Reference>(new Error("Reference.Empty", "Reference is required"));

        var normalized = reference.Trim().ToUpperInvariant();

        if (normalized.Length > MaxLength || !normalized.StartsWith(Prefix, StringComparison.Ordinal))
            return Result.Failure<Reference>(new Error("Reference.InvalidFormat", $"Reference must have the form {Prefix}NNNNNN (at least {MinDigits} digits)"));

        var digits = normalized[Prefix.Length..];

        if (digits.Length < MinDigits || digits.Length > MaxDigits || !digits.All(char.IsAsciiDigit))
            return Result.Failure<Reference>(new Error("Reference.InvalidFormat", $"Reference must have the form {Prefix}NNNNNN (at least {MinDigits} digits)"));

        return Result.Success(new Reference(normalized));
    }

    /// <summary>
    /// Genera la siguiente referencia a partir del valor del contador por tenant
    /// (<c>LastNumber</c>: número de la última referencia emitida; 0 para un tenant sin
    /// incidencias). Solo forma: el incremento atómico del contador es de Infrastructure
    /// (T3, <c>UPDATE</c> + lectura del valor resultante); Domain no conoce persistencia.
    /// Rechaza contadores negativos y los que produzcan referencias de más de
    /// <see cref="MaxDigits"/> dígitos (desbordamiento absurdo; con <see cref="int"/> es
    /// guarda defensiva, no alcanzable en la práctica).
    /// </summary>
    public static Result<Reference> Next(int counterValue)
    {
        if (counterValue < 0)
            return Result.Failure<Reference>(new Error("Reference.CounterNegative", "The reference counter cannot be negative"));

        var next = (long)counterValue + 1;

        if (next.ToString(CultureInfo.InvariantCulture).Length > MaxDigits)
            return Result.Failure<Reference>(new Error("Reference.CounterOverflow", $"The reference counter exceeded {MaxDigits} digits"));

        return Result.Success(new Reference(Prefix + next.ToString("D" + MinDigits, CultureInfo.InvariantCulture)));
    }

    public static implicit operator string(Reference reference) => reference.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
