using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>IncidentDescription</c> (spec 006, §3, D2): Markdown libre 1–10.000,
/// sin validación de sintaxis y sin recorte (el espacio puede ser significativo).
/// </summary>
public class IncidentDescriptionTests
{
    [Fact]
    public void IncidentDescription_Create_WithMarkdown_AcceptsWithoutSyntaxValidation()
    {
        var markdown = "## Pasos\n1. Encender\n2. Reiniciar";

        var result = IncidentDescription.Create(markdown);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(markdown); // contenido libre: se almacena tal cual
    }

    [Fact]
    public void IncidentDescription_Create_DoesNotTrim()
    {
        var result = IncidentDescription.Create("  Descripción con espacios  ");

        result.Value.Value.Should().Be("  Descripción con espacios  ");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IncidentDescription_Create_Empty_ReturnsEmptyError(string? description)
    {
        var result = IncidentDescription.Create(description);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("IncidentDescription.Empty");
    }

    [Fact]
    public void IncidentDescription_Create_With10000Characters_Accepts()
    {
        var description = new string('a', IncidentDescription.MaxLength);

        var result = IncidentDescription.Create(description);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void IncidentDescription_Create_With10001Characters_ReturnsTooLong()
    {
        var description = new string('a', IncidentDescription.MaxLength + 1);

        var result = IncidentDescription.Create(description);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("IncidentDescription.TooLong");
    }
}
