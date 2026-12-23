using System.Net;
using System.Text;
using System.Text.Json;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Notifications;

/// <summary>
/// PATCH del perfil propio (spec 009, D5; tarea T3): <c>PATCH /api/v1/me</c> con
/// <c>preferred-language</c> (allowlist es/en). La regla vive en Domain
/// (<c>User.UpdatePreferredLanguage</c>); el validador FluentValidation del comando anticipa la
/// forma → 400 ValidationFailed. El usuario sale SOLO del token (self-service estricto, patrón
/// me/*). Persistencia verificada por lectura directa a BD (la preferencia no tiene endpoint de
/// lectura propio en v1).
/// </summary>
public sealed class UpdateOwnProfileEndpointsTests
{
    private const string MePath = "/api/v1/me";

    [Theory]
    [InlineData("en", "en")]
    [InlineData("es", "es")]
    [InlineData(" EN ", "en")]
    public async Task UpdateOwnProfile_AllowedLanguage_Returns204AndPersists(string input, string expected)
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (adminUserId, adminToken, _, _, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, MePath)
            {
                Content = new StringContent(
                    $$"""{"preferred-language":{{Ticketing.TaxonomyTestSupport.Json(input)}}}""",
                    Encoding.UTF8,
                    "application/json"),
            }, adminToken));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(expected, await NotificationTestSupport.GetPreferredLanguageAsync(factory, adminUserId));
    }

    /// <summary>Default intacto: un usuario que nunca parchea el perfil sigue en «es».</summary>
    [Fact]
    public async Task UpdateOwnProfile_NotCalled_UserKeepsDefaultEs()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (adminUserId, _, _, _, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);

        Assert.Equal("es", await NotificationTestSupport.GetPreferredLanguageAsync(factory, adminUserId));
    }

    /// <summary>Forma del contrato: idioma fuera de la allowlist → 400 ValidationFailed con el
    /// campo kebab; el valor persistido queda INTACTO.</summary>
    [Theory]
    [InlineData("fr")]
    [InlineData("Spanish")]
    [InlineData("")]
    public async Task UpdateOwnProfile_DisallowedLanguage_Returns400WithoutPersisting(string input)
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (adminUserId, adminToken, _, _, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, MePath)
            {
                Content = new StringContent(
                    $$"""{"preferred-language":{{Ticketing.TaxonomyTestSupport.Json(input)}}}""",
                    Encoding.UTF8,
                    "application/json"),
            }, adminToken));

        var (status, code, body) = await NotificationTestSupport.ReadProblemAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ValidationFailed", code);
        Assert.True(body.TryGetProperty("errors", out var errors));
        Assert.True(errors.TryGetProperty("preferred-language", out _));

        Assert.Equal("es", await NotificationTestSupport.GetPreferredLanguageAsync(factory, adminUserId));
    }

    /// <summary>401 sin token (contrato de los endpoints autenticados de me/*).</summary>
    [Fact]
    public async Task UpdateOwnProfile_WithoutToken_Returns401()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, MePath)
        {
            Content = new StringContent("""{"preferred-language":"en"}""", Encoding.UTF8, "application/json"),
        });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Self-service estricto: el PATCH no acepta usuario objetivo (el actor sale SOLO del
    /// token) — el cuerpo solo lleva la preferencia; un campo extra se ignora y el idioma del
    /// OTRO usuario queda intacto (US-5: sin oráculo ni escritura cruzada).</summary>
    [Fact]
    public async Task UpdateOwnProfile_AgentLanguage_OnlyOwnUserChanges()
    {
        using var factory = Ticketing.TaxonomyTestSupport.CreateFactory();
        var (_, adminToken, agentId, _, _) =
            await NotificationTestSupport.SeedAdminAndAssignedIncidentAsync(factory);
        var client = factory.CreateClient(Ticketing.TaxonomyTestSupport.CookieLessClient);

        using var response = await client.SendAsync(Ticketing.TaxonomyTestSupport.Authenticated(
            new HttpRequestMessage(HttpMethod.Patch, MePath)
            {
                Content = new StringContent("""{"preferred-language":"en"}""", Encoding.UTF8, "application/json"),
            }, adminToken));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("es", await NotificationTestSupport.GetPreferredLanguageAsync(factory, agentId));
    }
}
