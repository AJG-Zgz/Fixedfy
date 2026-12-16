using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>TaxonomyDescription</c> (spec 005, §3): opcional, ≤500, trim,
/// vacío → <c>null</c>.
/// </summary>
public class TaxonomyDescriptionTests
{
    [Fact]
    public void TaxonomyDescription_CreateOptional_Null_ReturnsSuccessWithNull()
    {
        var result = TaxonomyDescription.CreateOptional(null);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TaxonomyDescription_CreateOptional_EmptyOrWhitespace_ReturnsSuccessWithNull(string description)
    {
        var result = TaxonomyDescription.CreateOptional(description);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
    }

    [Fact]
    public void TaxonomyDescription_CreateOptional_ValidDescription_TrimsValue()
    {
        var result = TaxonomyDescription.CreateOptional("  Fallo del disco del servidor  ");

        result.IsSuccess.Should().BeTrue();
        result.Value!.Value.Should().Be("Fallo del disco del servidor");
    }

    [Fact]
    public void TaxonomyDescription_CreateOptional_DescriptionAtMaxLength_Succeeds()
    {
        var description = new string('a', TaxonomyDescription.MaxLength);

        var result = TaxonomyDescription.CreateOptional(description);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Value.Should().Be(description);
    }

    [Fact]
    public void TaxonomyDescription_CreateOptional_LongerThanMaxLength_ReturnsFailure()
    {
        var tooLong = new string('a', TaxonomyDescription.MaxLength + 1);

        var result = TaxonomyDescription.CreateOptional(tooLong);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TaxonomyDescription.TooLong");
    }
}
