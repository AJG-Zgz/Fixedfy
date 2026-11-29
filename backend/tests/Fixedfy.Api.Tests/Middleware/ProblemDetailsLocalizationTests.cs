using System.Net;
using System.Text.Json;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;
using Microsoft.AspNetCore.Http;

namespace Fixedfy.Api.Tests.Middleware;

/// <summary>
/// Spec 001 §7 (mensajes genéricos ES/EN en <c>.resx</c>) y delta <c>api-foundation</c> — convención
/// RFC7807 localizada por <c>Accept-Language</c> (tarea 2.7). La cultura por defecto del backend es
/// la española (<c>es-ES</c>), igual que en web y móvil; solo se admiten ES y EN.
/// </summary>
/// <remarks>
/// Los textos se esperan como literales: el test es un contrato black-box del cliente, no un espejo
/// del recurso. Si cambian los textos, cambia el contrato visible y este test debe avisar.
/// </remarks>
public sealed class ProblemDetailsLocalizationTests
{
    private const string ValidationTitleEs = "Error de validación";
    private const string ValidationDetailEs = "La solicitud no cumple las reglas de validación.";
    private const string ValidationTitleEn = "Validation failed";
    private const string ValidationDetailEn = "The request does not meet the validation rules.";

    // Espec 001 §7 common.error.generic: texto genérico del 500, sin detalle interno.
    private const string InternalTitleEs = "Error del servidor";
    private const string InternalDetailEs = "Algo salió inesperado. Inténtalo de nuevo.";
    private const string InternalTitleEn = "Server error";
    private const string InternalDetailEn = "Something went wrong. Please try again.";

    [Theory]
    [InlineData("es")]
    [InlineData("es-ES")]
    [InlineData("es-ES,es;q=0.9,en;q=0.8")]
    public async Task ProblemDetails_AcceptLanguageEs_ReturnsSpanishTitle(string acceptLanguage)
    {
        var problem = await GetProblemAsync(StatusCodes.Status400BadRequest, acceptLanguage);

        Assert.Equal(ValidationTitleEs, problem.Title);
        Assert.Equal(ValidationDetailEs, problem.Detail);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("en-US")]
    [InlineData("en-GB,en;q=0.9")]
    public async Task ProblemDetails_AcceptLanguageEn_ReturnsEnglishTitle(string acceptLanguage)
    {
        var problem = await GetProblemAsync(StatusCodes.Status400BadRequest, acceptLanguage);

        Assert.Equal(ValidationTitleEn, problem.Title);
        Assert.Equal(ValidationDetailEn, problem.Detail);
    }

    /// <summary>
    /// Sin cabecera, o con una cultura no admitida, se aplica el defecto español. Nunca se sirve
    /// una mezcla: la clave de recurso ausente no debe asomar al cliente (véase el test de paridad).
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("fr")]
    [InlineData("de-DE,fr;q=0.9")]
    [InlineData("klingon")]
    public async Task ProblemDetails_AcceptLanguageMissingOrUnsupported_ReturnsDefaultSpanishTitle(string? acceptLanguage)
    {
        var problem = await GetProblemAsync(StatusCodes.Status404NotFound, acceptLanguage);

        Assert.Equal("Recurso no encontrado", problem.Title);
    }

    [Theory]
    [InlineData("es", InternalTitleEs, InternalDetailEs)]
    [InlineData("en", InternalTitleEn, InternalDetailEn)]
    public async Task ProblemDetails_UnhandledException_ReturnsLocalizedGenericProblem(
        string acceptLanguage,
        string expectedTitle,
        string expectedDetail)
    {
        var problem = await GetProblemAsync(statusCode: null, acceptLanguage, unhandled: true);

        Assert.Equal(expectedTitle, problem.Title);
        Assert.Equal(expectedDetail, problem.Detail);
    }

    /// <summary>Matriz completa de los códigos convencionales de Fixedfy (spec 001 §4) en ES y EN.</summary>
    [Theory]
    [InlineData(StatusCodes.Status400BadRequest, "es", ValidationTitleEs)]
    [InlineData(StatusCodes.Status400BadRequest, "en", ValidationTitleEn)]
    [InlineData(StatusCodes.Status401Unauthorized, "es", "Autenticación requerida")]
    [InlineData(StatusCodes.Status401Unauthorized, "en", "Authentication required")]
    [InlineData(StatusCodes.Status403Forbidden, "es", "Acceso denegado")]
    [InlineData(StatusCodes.Status403Forbidden, "en", "Access denied")]
    [InlineData(StatusCodes.Status404NotFound, "es", "Recurso no encontrado")]
    [InlineData(StatusCodes.Status404NotFound, "en", "Resource not found")]
    [InlineData(StatusCodes.Status409Conflict, "es", "Conflicto de estado")]
    [InlineData(StatusCodes.Status409Conflict, "en", "State conflict")]
    [InlineData(StatusCodes.Status422UnprocessableEntity, "es", "Regla de dominio incumplida")]
    [InlineData(StatusCodes.Status422UnprocessableEntity, "en", "Domain rule violated")]
    public async Task ProblemDetails_ConventionalStatusCodes_UseLocalizedTitles(
        int statusCode,
        string acceptLanguage,
        string expectedTitle)
    {
        var problem = await GetProblemAsync(statusCode, acceptLanguage);

        Assert.Equal(expectedTitle, problem.Title);
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));
    }

    /// <summary>
    /// OWASP/ASVS: localizar no es filtrar. Ningún título ni descripción puede revelar tipo de
    /// excepción, ruta interna, stack o del marcador centinela del seam de pruebas.
    /// </summary>
    [Theory]
    [InlineData("es", StatusCodes.Status400BadRequest)]
    [InlineData("en", StatusCodes.Status400BadRequest)]
    [InlineData("es", StatusCodes.Status401Unauthorized)]
    [InlineData("es", StatusCodes.Status403Forbidden)]
    [InlineData("es", StatusCodes.Status404NotFound)]
    [InlineData("es", StatusCodes.Status409Conflict)]
    [InlineData("es", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("en", StatusCodes.Status422UnprocessableEntity)]
    public async Task ProblemDetails_LocalizedTitles_ContainNoInternalDetails(string acceptLanguage, int statusCode)
    {
        var problem = await GetProblemAsync(statusCode, acceptLanguage);

        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));
        Assert.DoesNotContain(TestFaultPaths.LeakMarker, problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("at Fixedfy", problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Fixedfy.Api", problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("__test-only", problem.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("es")]
    [InlineData("en")]
    public async Task ProblemDetails_UnhandledException_LocalizedBodyKeepsNoTechnicalDetail(string acceptLanguage)
    {
        var problem = await GetProblemAsync(statusCode: null, acceptLanguage, unhandled: true);

        Assert.Equal(HttpStatusCode.InternalServerError, problem.StatusCode);
        Assert.DoesNotContain(TestFaultPaths.LeakMarker, problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINELA", problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=secreto", problem.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("__test-only", problem.Body, StringComparison.Ordinal);

        // La correlación sigue presente con el cuerpo localizado.
        Assert.False(string.IsNullOrWhiteSpace(problem.Extensions.GetValueOrDefault(ProblemDetailsSetup.TraceIdExtension)));
    }

    private static async Task<LocalizedProblem> GetProblemAsync(
        int? statusCode,
        string? acceptLanguage,
        bool unhandled = false)
    {
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true);
        var client = factory.CreateClient();

        if (acceptLanguage is not null)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        var path = unhandled
            ? TestFaultPaths.UnhandledExceptionPath
            : $"{TestFaultPaths.StatusPath}/{statusCode}";

        var response = await client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        var extensions = root.EnumerateObject()
            .Where(property => property.Name != "type"
                               && property.Name != "title"
                               && property.Name != "status"
                               && property.Name != "detail"
                               && property.Name != "instance")
            .ToDictionary(
                property => property.Name,
                property => property.Value.ValueKind == JsonValueKind.Null
                    ? null
                    : property.Value.ToString());

        return new LocalizedProblem(
            response.StatusCode,
            root.TryGetProperty("type", out var type) ? type.GetString() : null,
            root.TryGetProperty("title", out var title) ? title.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() : null,
            body,
            extensions);
    }

    private sealed record LocalizedProblem(
        HttpStatusCode StatusCode,
        string? Type,
        string Title,
        string? Detail,
        string Body,
        IReadOnlyDictionary<string, string?> Extensions);
}
