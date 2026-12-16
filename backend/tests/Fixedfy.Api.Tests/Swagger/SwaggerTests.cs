using System.Net;
using System.Text.Json;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;

namespace Fixedfy.Api.Tests.Swagger;

/// <summary>
/// Spec delta <c>api-foundation</c> — "Documentación OpenAPI restringida por entorno" (tarea 2.6).
/// </summary>
public sealed class SwaggerTests
{
    [Fact]
    public async Task SwaggerJson_InDevelopment_VersionsV1()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.DevelopmentEnvironment);

        var response = await factory.CreateClient().GetAsync(OpenApiSetup.DocumentPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        // Documento versionado v1 (decisión del orquestador: no se inventan rutas /api/v1 de
        // negocio porque la decisión P1 de spec 001 prohíbe endpoints de negocio en esta fase).
        // Ojo: MapHealthChecks NO puebla el documento OpenAPI en Swashbuckle 6.6 — las rutas de
        // salud quedan fuera de "paths" (verificado); se documentan explícitamente cuando el
        // contrato de negocio llegue con sus controllers.
        Assert.Equal("v1", root.GetProperty("info").GetProperty("version").GetString());
        Assert.Equal("Fixedfy API", root.GetProperty("info").GetProperty("title").GetString());
        Assert.True(root.TryGetProperty("paths", out var paths));
        Assert.Contains("/", paths.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Swagger_InProduction_NotFound()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.ProductionEnvironment);
        var client = factory.CreateClient();

        var ui = await client.GetAsync("/swagger");
        var json = await client.GetAsync(OpenApiSetup.DocumentPath);

        Assert.Equal(HttpStatusCode.NotFound, ui.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, json.StatusCode);
    }

    [Fact]
    public async Task Swagger_InDevelopment_UiIsAvailable()
    {
        using var factory = new FixedfyApiFactory(environment: FixedfyApiFactory.DevelopmentEnvironment);

        var response = await factory.CreateClient().GetAsync("/swagger/index.html");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Spec 004 (T5): el documento OpenAPI expone los endpoints de 2FA/privacidad y documenta los
    /// valores de UN SOLO USO/MOSTRAR (secret/otpauth-uri/two-factor-token/recovery-codes).
    /// </summary>
    [Fact]
    public async Task SwaggerJson_DocumentsTwoFactorSingleUseValues()
    {
        using var factory = new FixedfyApiFactory();

        var response = await factory.CreateClient().GetAsync(OpenApiSetup.DocumentPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(document);
        var paths = json.RootElement.GetProperty("paths").EnumerateObject().Select(path => path.Name).ToList();

        Assert.Contains("/api/v1/me/2fa/setup", paths);
        Assert.Contains("/api/v1/me/2fa/activate", paths);
        Assert.Contains("/api/v1/me/2fa/recovery-codes/regenerate", paths);
        Assert.Contains("/api/v1/me/2fa/disable", paths);
        Assert.Contains("/api/v1/auth/2fa/verify", paths);
        Assert.Contains("/api/v1/me/export", paths);
        Assert.Contains("/api/v1/me", paths);

        // El secreto y el challenge se documentan como de un solo uso/mostrar (spec §5).
        Assert.Contains("Se muestra UNA VEZ", document, StringComparison.Ordinal);
        Assert.Contains("solo propósito", document, StringComparison.Ordinal);
    }
}
