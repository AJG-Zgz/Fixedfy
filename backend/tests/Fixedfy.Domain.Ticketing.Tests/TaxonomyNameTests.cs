using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>TaxonomyName</c> (spec 005, §3): longitud 1..100, trim y <c>NameKey</c>
/// normalizado (trim + mayúsculas invariante), base de la unicidad por tenant.
/// </summary>
public class TaxonomyNameTests
{
    [Fact]
    public void TaxonomyName_Create_ValidName_TrimsAndKeepsValue()
    {
        var result = TaxonomyName.Create("  Software  ");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("Software");
    }

    [Fact]
    public void TaxonomyName_Create_NameAtMaxLength_Succeeds()
    {
        var name = new string('a', TaxonomyName.MaxLength);

        var result = TaxonomyName.Create(name);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void TaxonomyName_Create_EmptyOrWhitespace_ReturnsFailure(string? name)
    {
        var result = TaxonomyName.Create(name!);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TaxonomyName.Empty");
    }

    [Fact]
    public void TaxonomyName_Create_LongerThanMaxLength_ReturnsFailure()
    {
        var tooLong = new string('a', TaxonomyName.MaxLength + 1);

        var result = TaxonomyName.Create(tooLong);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TaxonomyName.TooLong");
    }

    [Fact]
    public void TaxonomyName_Create_ValidName_NameKeyIsUppercaseInvariant()
    {
        var result = TaxonomyName.Create("Redes y conectividad");

        result.Value.NameKey.Should().Be("REDES Y CONECTIVIDAD");
    }

    [Fact]
    public void TaxonomyName_NameKey_SameNameDifferentCaseAndSpaces_AreEqual()
    {
        // Unicidad por tenant (D2): la comparación de duplicados es insensible a mayúsculas
        // y a espacios de borde, sin depender de collations del motor (dual-BD).
        var software = TaxonomyName.Create("Software").Value;
        var softwarePaddedLower = TaxonomyName.Create("software ").Value;

        software.NameKey.Should().Be(softwarePaddedLower.NameKey);
        softwarePaddedLower.NameKey.Should().Be("SOFTWARE");
    }

    [Fact]
    public void TaxonomyName_NameKey_DifferentNames_AreDifferent()
    {
        var hardware = TaxonomyName.Create("Hardware").Value;
        var software = TaxonomyName.Create("Software").Value;

        hardware.NameKey.Should().NotBe(software.NameKey);
    }

    [Fact]
    public void TaxonomyName_ValueObjectEquality_SameTrimmedValue_AreEqual()
    {
        var a = TaxonomyName.Create("Software").Value;
        var b = TaxonomyName.Create(" Software ").Value;

        a.Should().Be(b);
    }
}
