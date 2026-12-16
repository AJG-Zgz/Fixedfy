using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests de <c>TaxonomyDefaults</c> (spec 005, D5): definiciones semilla con nombres y órdenes
/// estables que Application materializa en la semilla perezosa (D3).
/// </summary>
public class TaxonomyDefaultsTests
{
    [Fact]
    public void TaxonomyDefaults_Categories_HaveFiveExactDefaultNames()
    {
        TaxonomyDefaults.Categories.Should().HaveCount(5);
        TaxonomyDefaults.Categories.Select(definition => definition.Name).Should().Equal(
            "Hardware",
            "Software",
            "Redes y conectividad",
            "Cuentas y accesos",
            "Otro");
    }

    [Fact]
    public void TaxonomyDefaults_Categories_AreMaterializableByDomainFactories()
    {
        foreach (var definition in TaxonomyDefaults.Categories)
        {
            var result = Category.Create(OrganizationId.From(Guid.NewGuid()), definition.Name, definition.Description, TestClock.Default);

            result.IsSuccess.Should().BeTrue($"'{definition.Name}' debe poder materializarse como Category");
            result.Value.NameKey.Should().Be(definition.Name.ToUpperInvariant());
        }
    }

    [Fact]
    public void TaxonomyDefaults_Categories_HaveNoDescriptions()
    {
        // Decisión documentada (T1): "Otro" y el resto nacen sin descripción; el TenantAdmin la añade si quiere.
        TaxonomyDefaults.Categories.Should().OnlyContain(definition => definition.Description == null);
    }

    [Fact]
    public void TaxonomyDefaults_Priorities_HaveFourExactDefaultNamesWithOrdersOneToFour()
    {
        TaxonomyDefaults.Priorities.Should().HaveCount(4);
        TaxonomyDefaults.Priorities.Select(definition => definition.Name).Should().Equal(
            "Baja",
            "Media",
            "Alta",
            "Crítica");
        TaxonomyDefaults.Priorities.Select(definition => definition.SortOrder).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public void TaxonomyDefaults_Priorities_AreMaterializableByDomainFactories()
    {
        foreach (var definition in TaxonomyDefaults.Priorities)
        {
            var result = Priority.Create(OrganizationId.From(Guid.NewGuid()), definition.Name, definition.SortOrder, TestClock.Default);

            result.IsSuccess.Should().BeTrue($"'{definition.Name}' debe poder materializarse como Priority");
            result.Value.SortOrder.Value.Should().Be(definition.SortOrder);
        }
    }
}
