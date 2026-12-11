using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

public class SlugTests
{
    [Theory]
    [InlineData("acme")]
    [InlineData("acme-soporte")]
    [InlineData("a1b2c3")]
    [InlineData("0123456789")]
    public void Slug_Create_ValidSlug_Succeeds(string validSlug)
    {
        var result = Slug.Create(validSlug);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(validSlug);
    }

    [Fact]
    public void Slug_Create_ReservedSlug_ReturnsFailure()
    {
        // Slugs reservados decididos en el gate (F-04): api, admin, www, mail, static, auth, support, help, app.
        var reservedSlugs = new[] { "api", "admin", "www", "mail", "static", "auth", "support", "help", "app" };

        foreach (var reserved in reservedSlugs)
        {
            var result = Slug.Create(reserved);

            result.IsFailure.Should().BeTrue($"'{reserved}' está reservado");
            result.Error.Code.Should().Be("Slug.Reserved");
        }
    }

    [Theory]
    [InlineData("ab")]          // 2 caracteres → TooShort
    [InlineData("a")]           // 1 carácter
    [InlineData("")]            // vacío
    [InlineData("  ")]          // solo espacios
    public void Slug_Create_TooShortOrEmpty_ReturnsFailure(string shortSlug)
    {
        var result = Slug.Create(shortSlug);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().BeOneOf("Slug.TooShort", "Slug.Empty");
    }

    [Fact]
    public void Slug_Create_TooLong_ReturnsFailure()
    {
        // 51 caracteres con formato válido de por sí.
        var tooLong = "a" + new string('b', 50);

        var result = Slug.Create(tooLong);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Slug.TooLong");
    }

    [Fact]
    public void Slug_Create_AtUpperBound_50Chars_Succeeds()
    {
        var maxLength = "a" + new string('b', 48) + "z"; // exactamente 50

        var result = Slug.Create(maxLength);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().HaveLength(50);
    }

    [Theory]
    [InlineData("Acme")]        // mayúscula
    [InlineData("ac me")]       // espacio
    [InlineData("-acme")]       // guion inicial
    [InlineData("acme-")]       // guion final
    [InlineData("ac_me")]       // guion bajo
    [InlineData("acme!")]       // símbolo
    [InlineData("ácmé")]        // no-ASCII
    public void Slug_Create_InvalidFormat_ReturnsFailure(string invalidSlug)
    {
        var result = Slug.Create(invalidSlug);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Slug.InvalidFormat");
    }

    [Fact]
    public void Slug_Create_TwoSlugsDifferingOnlyInCase_AreDistinctAndLowercaseIsRequired()
    {
        var lower = Slug.Create("acme").Value;

        var upper = Slug.Create("ACME");

        upper.IsFailure.Should().BeTrue(); // Sin normalización: se rechaza, no se pasa a minúsculas
        lower.Value.Should().Be("acme");
    }

    [Fact]
    public void Slug_Create_RespectsNoNormalization_RejectsSurroundingWhitespace()
    {
        var result = Slug.Create(" acme ");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Slug.InvalidFormat");
    }
}
