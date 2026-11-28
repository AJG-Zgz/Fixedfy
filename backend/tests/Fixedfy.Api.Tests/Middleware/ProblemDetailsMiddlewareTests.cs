using System.Net;
using System.Text.Json;
using Fixedfy.Api.Middleware;
using Fixedfy.Api.Setup;
using Fixedfy.Api.Tests.TestSupport;
using Microsoft.AspNetCore.Http;

namespace Fixedfy.Api.Tests.Middleware;

/// <summary>
/// Spec delta <c>api-foundation</c> — "Convención de errores RFC7807" — y correlación
/// <c>X-Trace-Id</c> (tareas 2.4 y 2.5).
/// </summary>
/// <remarks>
/// El endpoint que lanza la excepción vive en el host de prueba (<see cref="TestFaultMiddleware"/>),
/// nunca en el producto (spec 001 plan §4).
/// </remarks>
public sealed class ProblemDetailsMiddlewareTests
{
    [Fact]
    public async Task ProblemDetails_UnhandledException_ReturnsRfc7807()
    {
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true);

        var response = await factory.CreateClient().GetAsync(TestFaultMiddleware.UnhandledExceptionPath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        Assert.Equal(500, root.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("type").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("title").GetString()));

        // OWASP: ni el mensaje de la excepción ni la traza pueden salir del servidor.
        Assert.DoesNotContain(TestFaultMiddleware.LeakMarker, body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
        Assert.DoesNotContain("at Fixedfy", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status401Unauthorized)]
    [InlineData(StatusCodes.Status403Forbidden)]
    [InlineData(StatusCodes.Status404NotFound)]
    [InlineData(StatusCodes.Status409Conflict)]
    [InlineData(StatusCodes.Status422UnprocessableEntity)]
    public async Task ProblemDetails_ConventionalStatusCodes_ReturnRfc7807(int statusCode)
    {
        // Mapeo común verificado sobre una ruta inexistente del pipeline real: el middleware de
        // códigos de estado convierte cualquier error vacío en application/problem+json.
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true);

        var response = await factory.CreateClient()
            .GetAsync($"{TestFaultMiddleware.StatusPath}/{statusCode}");

        Assert.Equal((HttpStatusCode)statusCode, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(statusCode, document.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task ProblemDetails_UnhandledException_ExposesTraceIdForCorrelation()
    {
        using var factory = new FixedfyApiFactory(enableTestFaultEndpoint: true);
        const string traceId = "0af7651916cd43dd8448eb211c80319c";

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TraceCorrelationMiddleware.HeaderName, traceId);

        var response = await client.GetAsync(TestFaultMiddleware.UnhandledExceptionPath);
        var body = await response.Content.ReadAsStringAsync();

        // La cabecera sobrevive a la limpieza de la respuesta hecha por el manejador de excepciones.
        Assert.Equal(traceId, Single(response, TraceCorrelationMiddleware.HeaderName));

        using var document = JsonDocument.Parse(body);
        Assert.Equal(traceId, document.RootElement.GetProperty(ProblemDetailsSetup.TraceIdExtension).GetString());
    }
}

/// <summary>Correlación request-response (capability <c>observability</c>, tarea 2.4).</summary>
public sealed class TraceCorrelationTests
{
    [Theory]
    [InlineData("/")]
    [InlineData(HealthSetup.LivePath)]
    [InlineData(HealthSetup.ReadyPath)]
    public async Task TraceCorrelation_RequestWithoutHeader_ReturnsGeneratedTraceId(string path)
    {
        using var factory = new FixedfyApiFactory();

        var response = await factory.CreateClient().GetAsync(path);

        var traceId = Single(response, TraceCorrelationMiddleware.HeaderName);
        Assert.False(string.IsNullOrWhiteSpace(traceId));
        Assert.Matches("^[0-9a-f]{32}$", traceId);
    }

    [Fact]
    public async Task TraceCorrelation_RequestWithHeader_ReusesProvidedTraceId()
    {
        using var factory = new FixedfyApiFactory();
        const string provided = "0af7651916cd43dd8448eb211c80319c";

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TraceCorrelationMiddleware.HeaderName, provided);

        var first = await client.GetAsync("/");
        var second = await client.GetAsync("/");

        Assert.Equal(provided, Single(first, TraceCorrelationMiddleware.HeaderName));
        Assert.Equal(provided, Single(second, TraceCorrelationMiddleware.HeaderName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("corto")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData("0af7651916cd43dd8448eb211c80319c\r\nX-Injected: si")]
    [InlineData("0af7651916cd43dd8448eb211c80319c-0af7651916cd43dd8448eb211c80319c-extenso-extenso")]
    public async Task TraceCorrelation_RequestWithMalformedHeader_GeneratesOwnTraceId(string provided)
    {
        using var factory = new FixedfyApiFactory();

        var request = new HttpRequestMessage(HttpMethod.Get, factory.CreateClient().BaseAddress!);
        if (provided.Length > 0)
        {
            // Se añade vía cabecera de petición; los valores ilegales son rechazados por el cliente.
            request.Headers.TryAddWithoutValidation(TraceCorrelationMiddleware.HeaderName, provided);
        }

        var response = await factory.CreateClient().SendAsync(request);

        var traceId = Single(response, TraceCorrelationMiddleware.HeaderName);
        Assert.Matches("^[0-9a-f]{32}$", traceId);
        if (provided.Length > 0)
        {
            Assert.DoesNotContain(provided, traceId, StringComparison.Ordinal);
        }
    }

    private static string Single(HttpResponseMessage response, string headerName)
    {
        Assert.True(response.Headers.TryGetValues(headerName, out var values));
        return Assert.Single(values!);
    }
}
