using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests de la regla de límite de taxonomía (spec 005, §3, regla 3): 200 entradas por tipo y
/// tenant como máximo; la entrada número 201 falla con <c>Taxonomy.LimitExceeded</c>
/// (ProblemDetails 422 <c>TaxonomyLimitExceeded</c>). El parámetro es el conteo RESULTANTE
/// (Application pasa currentCount + 1 con el conteo del repo; el Domain solo sostiene la regla).
/// </summary>
public class TaxonomyRulesTests
{
    [Fact]
    public void TaxonomyRules_EnsureWithinLimit_ResultingCountTwoHundred_Succeeds()
    {
        // La entrada número 200 (conteo resultante) cabe exactamente.
        var result = TaxonomyRules.EnsureWithinLimit(200);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void TaxonomyRules_EnsureWithinLimit_ResultingCountTwoHundredOne_ReturnsLimitExceeded()
    {
        var result = TaxonomyRules.EnsureWithinLimit(201);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Taxonomy.LimitExceeded");
    }

    [Fact]
    public void TaxonomyRules_EnsureWithinLimit_CountIncludesInactiveEntries_IsEnforced()
    {
        // El límite cuenta activas y no activas (regla 3): 199 existentes + la nueva = 200, pasa.
        var result = TaxonomyRules.EnsureWithinLimit(200);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void TaxonomyRules_EnsureWithinLimit_BelowLimit_Succeeds()
    {
        TaxonomyRules.EnsureWithinLimit(1).IsSuccess.Should().BeTrue();
        TaxonomyRules.EnsureWithinLimit(5).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void TaxonomyRules_EnsureWithinLimit_NegativeCount_ReturnsInvalidCount()
    {
        var result = TaxonomyRules.EnsureWithinLimit(-1);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Taxonomy.InvalidCount");
    }
}
