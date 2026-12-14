using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Tests del VO <see cref="TwoFactorSecret"/> (spec 004, §3/D5): cifra opaca, igualdad por
/// valor, no vacío y sin filtrar su contenido en <c>ToString</c>. Domain no conoce AES ni HKDF.
/// </summary>
public class TwoFactorSecretTests
{
    [Fact]
    public void TwoFactorSecret_Create_ValidCipher_WrapsValueAndDoesNotLeak()
    {
        var result = TwoFactorSecret.Create("base64-opaque-cipher");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("base64-opaque-cipher");
        result.Value.ToString().Should().Be("[PROTECTED]"); // nunca filtra la cifra
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TwoFactorSecret_Create_EmptyOrWhitespaceCipher_ReturnsFailure(string cipher)
    {
        var result = TwoFactorSecret.Create(cipher);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TwoFactorSecret.Empty");
    }

    [Fact]
    public void TwoFactorSecret_Create_NullCipher_ReturnsFailure()
    {
        var result = TwoFactorSecret.Create(null!);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TwoFactorSecret.Empty");
    }

    [Fact]
    public void TwoFactorSecret_Equality_IsByValue()
    {
        var first = TwoFactorSecret.Create("same-cipher").Value;
        var second = TwoFactorSecret.Create("same-cipher").Value;
        var other = TwoFactorSecret.Create("other-cipher").Value;

        first.Equals(second).Should().BeTrue();
        first.Equals(other).Should().BeFalse();
        (first == second).Should().BeTrue();
        (first != other).Should().BeTrue();
    }
}
