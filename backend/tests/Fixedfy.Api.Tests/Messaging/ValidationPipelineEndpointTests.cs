using System.Net;
using System.Text;
using System.Text.Json;
using Fixedfy.Api;
using Fixedfy.Api.Tests.TestSupport;
using Fixedfy.Application.Messaging;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fixedfy.Api.Tests.Messaging;

/// <summary>
/// Tarea 4.3 (rojo) — integración del pipeline CQRS (plan §10): un comando enviado por el endpoint
/// del seam produce <c>400 application/problem+json</c> (RFC 7807) con <c>code:"ValidationFailed"</c>
/// y la propiedad <c>errors</c> con claves de campo kebab-case, título localizado (T2.7) y
/// <c>trace-id</c>. El handler no ejecuta jamás un comando inválido (ausencia del eco en la
/// respuesta); el comando válido devuelve el resultado del handler.
/// </summary>
/// <remarks>
/// El endpoint vive en el seam <c>/__test-only</c> (gated <c>Testing:FaultEndpoint=true</c> +
/// <c>!Production</c>): spec 001 plan §4 prohíbe exponer un endpoint artificial de validación en
/// el producto. No requiere identidad: la validación es de forma, previa a cualquier operación de
/// tenant (y el comando del seam no toca datos).
/// </remarks>
public sealed class ValidationPipelineEndpointTests
{
    private const string ValidationPath = "/__test-only/validation";

    [Theory]
    [InlineData("no-es-un-email", "", "Error de validación")]
    [InlineData(null, null, "Error de validación")]
    public async Task ValidationEndpoint_CommandWithErrors_Returns400Rfc7807WithKebabErrors(
        string? email,
        string? displayName,
        string expectedTitle)
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();

        var json = BuildPayload(email, displayName);
        var response = await client.PostAsync(ValidationPath,
            new StringContent(json, Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        Assert.Equal(400, root.GetProperty("status").GetInt32());
        Assert.Equal("ValidationFailed", root.GetProperty("code").GetString());
        Assert.Equal(expectedTitle, root.GetProperty("title").GetString());

        // Errores: claves kebab-case (no PascalCase/camelCase del miembro C#) y arrays de mensajes.
        var errors = root.GetProperty("errors");
        var keys = errors.EnumerateObject().Select(property => property.Name).ToList();

        Assert.Contains("email", keys);
        Assert.Contains("display-name", keys);
        Assert.All(keys, key => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", key));
        Assert.All(errors.EnumerateObject(), property =>
            Assert.Equal(JsonValueKind.Array, property.Value.ValueKind));

        // El handler jamás corrió: ni su eco ni rastro técnico en el cuerpo.
        Assert.DoesNotContain("handler-ejecutado", body, StringComparison.Ordinal);
        Assert.DoesNotContain("ValidationFailedException", body, StringComparison.Ordinal);
        Assert.True(root.TryGetProperty("trace-id", out _), "El 400 de validación debe llevar trace-id.");
    }

    [Fact]
    public async Task ValidationEndpoint_AcceptLanguageEnglish_KeepsLocalizedTitle()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Accept-Language", "en");

        var response = await client.PostAsync(ValidationPath,
            new StringContent(BuildPayload("no-es-un-email", ""), Encoding.UTF8, "application/json"));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Validation failed", document.RootElement.GetProperty("title").GetString());
        Assert.Equal("ValidationFailed", document.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ValidationEndpoint_ValidCommand_HandlerRunsAndReturnsResult()
    {
        using var factory = CreateFactory();
        var client = factory.CreateClient();

        var response = await client.PostAsync(ValidationPath,
            new StringContent(BuildPayload("dev@fixedfy.test", "Fix"), Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        Assert.True(document.RootElement.GetProperty("executed").GetBoolean());
        Assert.Equal("handler-ejecutado", document.RootElement.GetProperty("result").GetString());
    }

    /// <summary>
    /// Composición DI (tarea 4.4): el host real resuelve <see cref="ISender"/> y el
    /// <c>ValidationBehavior</c> está activo en la cadena del pipeline para el comando del seam.
    /// </summary>
    [Fact]
    public void Messaging_ApiHost_ResolvesSenderWithValidationBehaviorActive()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();

        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        Assert.NotNull(sender);

        var behaviors = scope.ServiceProvider
            .GetServices<IPipelineBehavior<SeamValidationCommand, string>>()
            .ToList();

        Assert.Contains(behaviors,
            behavior => behavior.GetType() == typeof(ValidationBehavior<SeamValidationCommand, string>));

        // Composición completa: el escáner con includeInternalTypes registra el validator del seam
        // (refutó el verde-falso inicial: sin la bandera, validators=0 y el 400 era inalcanzable).
        var validators = scope.ServiceProvider
            .GetServices<FluentValidation.IValidator<SeamValidationCommand>>()
            .ToList();

        Assert.NotEmpty(validators);
    }

    private static string BuildPayload(string? email, string? displayName)
    {
        static string Json(string? value) => value is null ? "null" : JsonSerializer.Serialize(value);

        return $$"""{"email":{{Json(email)}},"display-name":{{Json(displayName)}}}""";
    }

    private static FixedfyApiFactory CreateFactory() => new(enableTestFaultEndpoint: true);
}
