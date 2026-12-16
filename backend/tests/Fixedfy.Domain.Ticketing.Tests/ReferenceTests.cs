using Fixedfy.Domain.Ticketing.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Ticketing.Tests;

/// <summary>
/// Tests del VO <c>Reference</c> (spec 006, §3, D1): forma <c>INC-NNNNNN</c>, normalización
/// a mayúsculas, crecimiento natural ≥6 dígitos y guardas del contador en <c>Next</c>.
/// </summary>
public class ReferenceTests
{
    // ------------------------------------------------------------------ Create

    [Theory]
    [InlineData("INC-000001")]
    [InlineData("inc-000001")]
    [InlineData("Inc-000001")]
    [InlineData("  INC-000001  ")]
    public void Reference_Create_WithValidForm_AcceptsAndNormalizesToUppercase(string input)
    {
        var result = Reference.Create(input);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("INC-000001");
    }

    [Fact]
    public void Reference_Create_WithSevenDigits_AcceptsNaturalGrowth()
    {
        var result = Reference.Create("INC-1000000");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("INC-1000000");
    }

    [Fact]
    public void Reference_Create_WithMaxDigits_Accepts()
    {
        var result = Reference.Create("INC-9999999999");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("INC-9999999999");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Reference_Create_Empty_ReturnsEmptyError(string? input)
    {
        var result = Reference.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reference.Empty");
    }

    [Theory]
    [InlineData("inc-5")] // menos de 6 dígitos
    [InlineData("INC-")]
    [InlineData("INC-ABC123")] // no dígitos
    [InlineData("INC-12345")] // 5 dígitos
    [InlineData("INC-00000000001")] // 11 dígitos: supera el rango razonable
    [InlineData("TCK-000001")] // prefijo literal incorrecto
    [InlineData("INC-00000A")] // dígito no ascii
    [InlineData("INC 000001")] // separador incorrecto
    public void Reference_Create_WithInvalidForm_ReturnsInvalidFormat(string input)
    {
        var result = Reference.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reference.InvalidFormat");
    }

    [Fact]
    public void Reference_Create_CaseOnlyDifferences_AreEqual()
    {
        var a = Reference.Create("inc-000042").Value;
        var b = Reference.Create("INC-000042").Value;

        a.Should().Be(b); // igualdad por valor del VO
    }

    [Fact]
    public void Reference_ToString_ReturnsNormalizedValue()
    {
        var reference = Reference.Create("inc-000001").Value;

        reference.ToString().Should().Be("INC-000001");
    }

    // ------------------------------------------------------------------ Next

    [Fact]
    public void Reference_Next_FromZero_ReturnsFirstReference()
    {
        var result = Reference.Next(0);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("INC-000001");
    }

    [Fact]
    public void Reference_Next_FromFive_ReturnsZeroPaddedSixDigits()
    {
        var result = Reference.Next(5);

        result.Value.Value.Should().Be("INC-000006");
    }

    [Fact]
    public void Reference_Next_From999999_GrowsNaturallyToSevenDigits()
    {
        var result = Reference.Next(999999);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("INC-1000000");
    }

    [Fact]
    public void Reference_Next_ResultIsAWellFormedReference()
    {
        // Lo que genera Next siempre pasa Create (círculo forma/uso, T2 puede revalidar).
        var generated = Reference.Next(12345).Value;

        var parsed = Reference.Create(generated.Value);

        parsed.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Reference_Next_NegativeCounter_ReturnsFailure()
    {
        var result = Reference.Next(-1);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reference.CounterNegative");
    }

    [Fact]
    public void Reference_Next_MaxIntCounter_ReturnsTenDigitReferenceWithinRange()
    {
        // El guard de overflow (Reference.CounterOverflow) es defensivo: con parámetro int no es
        // alcanzable (int.MaxValue+1 = 2.147.483.648, exactamente 10 dígitos). Se documenta el
        // borde superior real del rango razonable.
        var result = Reference.Next(int.MaxValue);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("INC-2147483648");
    }
}
