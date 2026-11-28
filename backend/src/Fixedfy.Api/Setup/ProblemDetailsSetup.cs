using System.Diagnostics;
using Fixedfy.Api.Middleware;
using Microsoft.AspNetCore.Diagnostics;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Configuración RFC 7807 (<c>application/problem+json</c>) para la API.
/// </summary>
/// <remarks>
/// .NET 8 no expone <c>ProblemDetailsOptions.MapStatusCode</c> ni <c>IncludeExceptionDetails</c>
/// (APIs de .NET 9). El mapeo de códigos comunes se obtiene combinando:
/// <list type="number">
/// <item><c>AddProblemDetails</c> + <c>UseExceptionHandler</c>: excepciones no controladas → 500
/// problem+json sin detalle interno.</item>
/// <item><c>UseStatusCodePages</c>: respuestas de error vacías (400/401/403/404/409/422) →
/// problem+json con <c>type</c> y <c>title</c> estándar.</item>
/// </list>
/// <see cref="Customize"/> normaliza el título de los códigos convencionales de Fixedfy, añade
/// <c>trace-id</c> y elimina cualquier detalle técnico de un 5xx.
/// </remarks>
public static class ProblemDetailsSetup
{
    /// <summary>Extensión con el identificador de correlación en el cuerpo de error.</summary>
    public const string TraceIdExtension = "trace-id";

    /// <summary>Códigos convencionales de Fixedfy (spec 001 §4).</summary>
    internal static readonly IReadOnlyDictionary<int, string> ConventionalTitles =
        new Dictionary<int, string>
        {
            [StatusCodes.Status400BadRequest] = "Validation failed",
            [StatusCodes.Status401Unauthorized] = "Authentication required",
            [StatusCodes.Status403Forbidden] = "Access denied",
            [StatusCodes.Status404NotFound] = "Resource not found",
            [StatusCodes.Status409Conflict] = "State conflict",
            [StatusCodes.Status422UnprocessableEntity] = "Domain rule violated",
        };

    /// <summary>Registra <c>AddProblemDetails</c> con el enriquecimiento del contrato de error.</summary>
    public static IServiceCollection AddFixedfyProblemDetails(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddProblemDetails(options => options.CustomizeProblemDetails = Customize);
        return services;
    }

    /// <summary>
    /// Ajusta un <see cref="ProblemDetails"/> saliente: título convencional, correlación y
    /// supresión de detalles en errores de servidor.
    /// </summary>
    internal static void Customize(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        var httpContext = context.HttpContext;

        // Título convencional de Fixedfy como respaldo: ProblemDetails creados por código propio
        // sin Title. Los generados por la plataforma ya traen el título RFC 9110 estándar.
        if (string.IsNullOrEmpty(problem.Title)
            && ConventionalTitles.TryGetValue(problem.Status ?? 0, out var title))
        {
            problem.Title = title;
        }

        // Nunca exponer detalle de un 5xx: puede contener stack, rutas o cadenas de conexión.
        if (problem.Status >= StatusCodes.Status500InternalServerError)
        {
            problem.Detail = null;
            problem.Instance = null;
        }

        var traceId = ResolveTraceId(httpContext);
        if (traceId is null || httpContext.Response.HasStarted)
        {
            return;
        }

        // UseExceptionHandler limpia la respuesta: se reafirma la cabecera de correlación aquí.
        if (httpContext.Response.Headers[TraceCorrelationMiddleware.HeaderName].Count == 0)
        {
            httpContext.Response.Headers[TraceCorrelationMiddleware.HeaderName] = traceId;
        }

        if (!problem.Extensions.ContainsKey(TraceIdExtension))
        {
            problem.Extensions[TraceIdExtension] = traceId;
        }
    }

    private static string? ResolveTraceId(HttpContext context)
    {
        if (context.Items.TryGetValue(TraceCorrelationMiddleware.ItemKey, out var stored)
            && stored is string traceId
            && traceId.Length > 0)
        {
            return traceId;
        }

        var activityTraceId = Activity.Current?.TraceId;
        return activityTraceId is null || activityTraceId.Value == default
            ? null
            : activityTraceId.Value.ToHexString();
    }
}
