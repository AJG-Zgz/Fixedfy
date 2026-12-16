namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Defaults semilla de la taxonomía (spec 005, D3 + D5): definiciones de datos del tenant —
/// <b>no</b> instancias de agregado (no llevan reloj): Application las materializa con
/// <c>Category.Create</c>/<c>Priority.Create</c> en la semilla perezosa del primer GET,
/// emitiendo los eventos de creación normales. Los nombres se siembran en español (idioma base
/// del producto, D5) con nombres estables y son editables por el TenantAdmin. "Otro" nace sin
/// descripción (decisión documentada: describirlo restringiría el propósito catch-all del
/// tenant; no se marca ninguna entrada como no eliminable).
/// </summary>
public static class TaxonomyDefaults
{
    public static readonly IReadOnlyList<CategoryDefinition> Categories =
    [
        new CategoryDefinition("Hardware", null),
        new CategoryDefinition("Software", null),
        new CategoryDefinition("Redes y conectividad", null),
        new CategoryDefinition("Cuentas y accesos", null),
        new CategoryDefinition("Otro", null),
    ];

    public static readonly IReadOnlyList<PriorityDefinition> Priorities =
    [
        new PriorityDefinition("Baja", 1),
        new PriorityDefinition("Media", 2),
        new PriorityDefinition("Alta", 3),
        new PriorityDefinition("Crítica", 4),
    ];

    /// <summary>Definición de categoría semilla: nombre exacto a sembrar y descripción opcional.</summary>
    public sealed record CategoryDefinition(string Name, string? Description);

    /// <summary>Definición de prioridad semilla: nombre exacto y orden de presentación fijo (1..4).</summary>
    public sealed record PriorityDefinition(string Name, int SortOrder);
}
