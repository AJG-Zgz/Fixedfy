using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Estado del ciclo de vida de una incidencia (spec 006, §3, D5). En 006 existe un único
/// valor, <see cref="Open"/>; 007 añadirá los estados de transición (p. ej. InProgress,
/// Resolved) como nuevas instancias <c>static readonly</c> con este mismo constructor
/// privado (extensible sin romper el patrón de igualdad por valor ni la persistencia).
/// No se expone <c>Create(string)</c> en 006 para no congelar una superficie que 007
/// redefinirá; la persistencia usa el constructor privado (EF/Core) o la propiedad
/// <see cref="Value"/> como clave de conversión.
/// </summary>
public sealed class IncidentStatus : ValueObject
{
    /// <summary>Valor persistible del estado inicial (mapeado a <c>"open"</c> kebab-case en API).</summary>
    public const string OpenValue = "Open";

    public static readonly IncidentStatus Open = new(OpenValue);

    /// <summary>Valor persistible del estado.</summary>
    public string Value { get; }

    private IncidentStatus(string value) => Value = value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
