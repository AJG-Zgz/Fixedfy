using Fixedfy.Domain.Common;

namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Regla de límite de la taxonomía (spec 005, §3, regla 3): un tenant no puede superar
/// <see cref="MaxEntriesPerType"/> entradas <b>por tipo</b> (categorías ≤200, prioridades ≤200,
/// activas o no) → <c>Taxonomy.LimitExceeded</c>. El <b>conteo</b> lo hace Application con el
/// repo (Domain no tiene colección padre ni persistencia); el Domain solo sostiene la regla.
/// El parámetro es el <b>conteo resultante</b> (entradas actuales + la que se pretende crear:
/// Application pasa <c>currentCount + 1</c>), de modo que la entrada número 201 es la que
/// falla (US-3: "la entrada número 201 → 422"). El código de ProblemDetails asociado en la
/// API es <c>TaxonomyLimitExceeded</c>.
/// </summary>
public static class TaxonomyRules
{
    public const int MaxEntriesPerType = 200;

    public static Result EnsureWithinLimit(int resultingCount)
    {
        if (resultingCount < 0)
            return Result.Failure(new Error("Taxonomy.InvalidCount", "The entry count cannot be negative"));

        if (resultingCount > MaxEntriesPerType)
            return Result.Failure(new Error(
                "Taxonomy.LimitExceeded",
                $"A tenant cannot have more than {MaxEntriesPerType} entries of the same taxonomy type"));

        return Result.Success();
    }
}
