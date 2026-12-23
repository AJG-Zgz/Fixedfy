using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Reglas del idioma preferido del usuario (spec 009, D5/US-3; tarea T3): default «es», allowlist
/// cerrada es/en (invariante de DOMAIN — el validador FluentValidation del PATCH solo anticipa la
/// forma) y normalización (trim + minúsculas, ORDINAL). El valor alimenta la selección de
/// plantilla i18n del job de entrega de email; un dato inválido jamás persiste.
/// </summary>
public class UserPreferredLanguageTests
{
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    private User CreateUser() => User.Create(
        Email.Create("user@example.com").Value,
        PasswordHash.CreateFromHash("hashed-password"),
        _clock).Value;

    /// <summary>Spec 009 D5: el usuario NACE con «es» (default del producto, AGENTS §8).</summary>
    [Fact]
    public void User_Create_DefaultPreferredLanguage_IsEs()
    {
        var user = CreateUser();

        user.PreferredLanguage.Should().Be("es");
    }

    [Theory]
    [InlineData("es")]
    [InlineData("en")]
    [InlineData(" es ")]
    [InlineData("EN")]
    public void UpdatePreferredLanguage_AllowedValue_SucceedsAndNormalizes(string input)
    {
        var user = CreateUser();

        var result = user.UpdatePreferredLanguage(input);

        result.IsSuccess.Should().BeTrue();
        user.PreferredLanguage.Should().Be(input.Trim().ToLowerInvariant());
    }

    [Fact]
    public void UpdatePreferredLanguage_SecondUpdate_OverwritesPreviousValue()
    {
        var user = CreateUser();

        user.UpdatePreferredLanguage("en");
        user.UpdatePreferredLanguage("es");

        user.PreferredLanguage.Should().Be("es");
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("Spanish")]
    [InlineData("")]
    [InlineData("   ")]
    public void UpdatePreferredLanguage_DisallowedOrEmpty_ReturnsInvalidPreferredLanguage(string input)
    {
        var user = CreateUser();

        var result = user.UpdatePreferredLanguage(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidPreferredLanguage");
        // El valor previo queda INTACTO (la mutación solo ocurre con la regla satisfecha).
        user.PreferredLanguage.Should().Be("es");
    }

    [Fact]
    public void UpdatePreferredLanguage_Null_ReturnsInvalidPreferredLanguage()
    {
        var user = CreateUser();

        var result = user.UpdatePreferredLanguage(null);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidPreferredLanguage");
        user.PreferredLanguage.Should().Be("es");
    }

    /// <summary>La allowlist es EXACTAMENTE es/en (AGENTS §8: ES+EN obligatorios; las plantillas
    /// embebidas de Infrastructure cubren ambos — sin idioma sin plantilla).</summary>
    [Fact]
    public void AllowedPreferredLanguages_IsClosedCatalogOfEsAndEn()
    {
        User.AllowedPreferredLanguages.Should().BeEquivalentTo(new[] { "es", "en" });
    }
}
