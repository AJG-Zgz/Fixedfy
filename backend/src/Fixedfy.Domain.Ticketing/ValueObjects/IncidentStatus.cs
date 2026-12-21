using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing.ValueObjects;

/// <summary>
/// Estado del ciclo de vida de una incidencia (spec 006 §3; 007 D1/D5). Máquina de estados
/// cerrada de 4 valores: <see cref="Open"/>, <see cref="InProgress"/>, <see cref="Resolved"/>
/// y <see cref="Closed"/>, instanciados como <c>static readonly</c> con el mismo constructor
/// privado de 006 (extensible sin romper la igualdad por valor ni la persistencia). No se
/// expone <c>Create(string)</c>: fuera del ensamblado solo existen los cuatro singletons, y
/// <see cref="CanTransitionTo"/> es fail-closed (target null o desconocido → false). La
/// persistencia usa el constructor privado (EF Core) o <see cref="Value"/> como clave de
/// conversión; el API expone los valores en kebab-case (mapeo de presentación, ajeno a este VO).
///
/// Máquina D5 — únicas aristas declaradas:
/// <list type="bullet">
/// <item><c>Open→InProgress</c></item>
/// <item><c>InProgress→Resolved</c></item>
/// <item><c>Resolved→Closed</c> (el Reporter confirma el cierre, D2)</item>
/// <item><c>Resolved→Open</c> (reapertura, D1 — sin estado <c>Reopened</c> propio)</item>
/// </list>
/// <see cref="Closed"/> es TERMINAL: nada sale de Closed (la reapertura solo es posible desde
/// Resolved). Una vuelta atrás <c>InProgress→Open</c> NO está permitida en MVP: la spec no la
/// declara como arista y no se añade (registrado como posible mejora v1.1). Auto-transiciones
/// (p. ej. <c>Open→Open</c>) tampoco son aristas → false.
/// </summary>
public sealed class IncidentStatus : ValueObject
{
    /// <summary>Valor persistible del estado inicial (mapeado a <c>"open"</c> kebab-case en API).</summary>
    public const string OpenValue = "Open";

    /// <summary>Valor persistible de "en trabajo" (mapeado a <c>"in-progress"</c> kebab-case en API).</summary>
    public const string InProgressValue = "InProgress";

    /// <summary>Valor persistible de "resuelta" (mapeado a <c>"resolved"</c> kebab-case en API).</summary>
    public const string ResolvedValue = "Resolved";

    /// <summary>Valor persistible del estado terminal (mapeado a <c>"closed"</c> kebab-case en API).</summary>
    public const string ClosedValue = "Closed";

    public static readonly IncidentStatus Open = new(OpenValue);

    public static readonly IncidentStatus InProgress = new(InProgressValue);

    public static readonly IncidentStatus Resolved = new(ResolvedValue);

    /// <summary>Estado terminal: ninguna transición sale de él (D5).</summary>
    public static readonly IncidentStatus Closed = new(ClosedValue);

    /// <summary>Valor persistible del estado.</summary>
    public string Value { get; }

    private IncidentStatus(string value) => Value = value;

    /// <summary>
    /// Máquina de estados D5, fail-closed: solo las cuatro aristas declaradas devuelven
    /// <c>true</c>; cualquier otra combinación (incluidas auto-transiciones y salir de
    /// <see cref="Closed"/>) devuelve <c>false</c>. Target null → false. El caso "estado
    /// desconocido" es inalcanzable fuera del ensamblado (tipo <c>sealed</c> con constructor
    /// privado: no hay instancias más allá de los cuatro singletons); la rama por defecto del
    /// switch lo cubre igualmente por defensa en profundidad.
    /// </summary>
    public bool CanTransitionTo(IncidentStatus? target)
    {
        if (target is null)
            return false;

        return (Value, target.Value) switch
        {
            (OpenValue, InProgressValue) => true,
            (InProgressValue, ResolvedValue) => true,
            (ResolvedValue, ClosedValue) => true,
            (ResolvedValue, OpenValue) => true, // reapertura (D1/D5)
            _ => false, // Closed terminal, auto-transiciones y cualquier par no declarado
        };
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
