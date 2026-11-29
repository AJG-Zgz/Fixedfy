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
}
