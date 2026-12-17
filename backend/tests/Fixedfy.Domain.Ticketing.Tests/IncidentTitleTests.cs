using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>Tests del VO <c>IncidentTitle</c> (spec 006, §3): 1–150 caracteres tras recortar.</summary>
public class IncidentTitleTests
{
    [Fact]
    public void IncidentTitle_Create_WithSpaces_Trims()
    {
        var result = IncidentTitle.Create("  Impresora atascada  ");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("Impresora atascada");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IncidentTitle_Create_Empty_ReturnsEmptyError(string? title)
    {
        var result = IncidentTitle.Create(title);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("IncidentTitle.Empty");
    }

    [Fact]
    public void IncidentTitle_Create_With150Characters_Accepts()
    {
        var title = new string('a', IncidentTitle.MaxLength);

        var result = IncidentTitle.Create(title);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void IncidentTitle_Create_With151Characters_ReturnsTooLong()
    {
        var title = new string('a', IncidentTitle.MaxLength + 1);

        var result = IncidentTitle.Create(title);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("IncidentTitle.TooLong");
    }

    [Fact]
    public void IncidentTitle_ImplicitString_ReturnsValue()
    {
        string value = IncidentTitle.Create("Impresora atascada").Value;

        value.Should().Be("Impresora atascada");
    }
}
