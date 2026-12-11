using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

public class PasswordTests
{
    [Fact]
    public void Password_Create_Admin123_Succeeds()
    {
        // El seed dev del repo debe cumplir la política (spec 003 §6).
        var result = Password.Create("Admin123!");

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Password_Create_MinimumLength_8Chars_Succeeds()
    {
        var result = Password.Create("Aa1!aaaa"); // exactamente 8

        result.IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData("", "Password.Empty")]
    [InlineData("   ", "Password.Empty")]
    [InlineData("Ab1!", "Password.TooShort")]       // 4 caracteres
    [InlineData("Aa1!aaa", "Password.TooShort")]    // 7 caracteres (límite inferior-1)
    [InlineData("admin123!", "Password.MissingUppercase")]
    [InlineData("ADMIN123!", "Password.MissingLowercase")]
    [InlineData("Adminxxxx!", "Password.MissingDigit")]
    [InlineData("Admin1234", "Password.MissingSymbol")]
    [InlineData("Aa1 aaaa a", "Password.MissingSymbol")] // el espacio no cuenta como símbolo
    public void Password_Create_WeakPasswords_ReturnsFailureWithSpecificCode(string weak, string expectedCode)
    {
        var result = Password.Create(weak);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
    }

    [Fact]
    public void Password_Create_TooLong_ReturnsFailure()
    {
        var tooLong = "Aa1!" + new string('a', 125); // 129 > 128

        var result = Password.Create(tooLong);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Password.TooLong");
    }

    [Fact]
    public void Password_Create_MaximumLength_128Chars_Succeeds()
    {
        var maxLength = "Aa1!" + new string('a', 124); // exactamente 128

        var result = Password.Create(maxLength);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Password_ToString_NeverExposesPlaintext()
    {
        var password = Password.Create("Admin123!").Value;

        password.ToString().Should().Be("[PROTECTED]");
    }

    [Fact]
    public void Password_Equality_SameValue_AreEqual()
    {
        var first = Password.Create("Admin123!").Value;
        var second = Password.Create("Admin123!").Value;

        first.Should().Be(second);
    }
}
