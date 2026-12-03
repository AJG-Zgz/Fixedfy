using System.Diagnostics;
using Fixedfy.Api.Middleware;
using Fixedfy.Api.Resources;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;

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
/// <see cref="Customize"/> completa título y descripción de los códigos convencionales de Fixedfy
/// con los textos genéricos ES/EN de <see cref="ProblemDetailsTexts"/> (spec 001 §7) SOLO cuando
/// llegan vacíos —un <c>detail</c> explícito, como el de autenticación de spec 002, sobrevive—, añade
/// <c>trace-id</c> y elimina cualquier detalle técnico de un 5xx. Requiere que
/// <see cref="LocalizationSetup.UseFixedfyRequestLocalization"/> se haya aplicado antes en el
/// pipeline: sin feature de cultura se usa la del hilo, y el resultado sigue siendo un problema
/// válido RFC 7807.
/// </remarks>
public static class ProblemDetailsSetup
{
    /// <summary>Extensión con el identificador de correlación en el cuerpo de error.</summary>
    public const string TraceIdExtension = "trace-id";

    /// <summary>Registra <c>AddProblemDetails</c> con el enriquecimiento del contrato de error.</summary>
    public static IServiceCollection AddFixedfyProblemDetails(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Mapeos tipados ANTES del manejo por defecto: ExceptionHandlerMiddleware recorre los
        // IExceptionHandler en orden de registro (cuota ⇒ 403 {code}; validación ⇒ 400 {code,
        // errors}; lo demás ⇒ 500 genérico localizado).
        services.AddExceptionHandler<QuotaExceededExceptionHandler>();
        services.AddExceptionHandler<ValidationFailedExceptionHandler>();
        services.AddProblemDetails(options => options.CustomizeProblemDetails = Customize);
        return services;
    }

    /// <summary>
    /// Ajusta un <see cref="ProblemDetails"/> saliente: textos genéricos localizados (spec 001 §7),
    /// supresión de detalles en errores de servidor y correlación.
    /// </summary>
    internal static void Customize(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var problem = context.ProblemDetails;
        var httpContext = context.HttpContext;
        var status = problem.Status ?? StatusCodes.Status500InternalServerError;

        // 1) Un 5xx no puede sacar detalle técnico del servidor: ni mensaje de la excepción, que en
        //    desarrollo la plataforma rellena, ni instance (ruta), ni stack, ni cadena de conexión.
        if (status >= StatusCodes.Status500InternalServerError)
        {
            problem.Detail = null;
            problem.Instance = null;
        }

        // 2) Códigos convencionales de spec 001 §4 (+500): título y descripción genéricos del .resx
        //    en la cultura de la petición. Va después del paso 1 a propósito: el 500 solo puede
        //    mostrar la frase genérica, nunca lo que se acaba de borrar.
        //    Solo se RELLENA lo que venga vacío: un detail explícito (p. ej. el de autenticación de
        //    spec 002, tarea 3.3) es más preciso que el genérico y debe sobrevivir; los códigos que
        //    llegan sin textos (validación, 401/403 convencionales, 500) siguen viendo el genérico.
        //    Si el recurso no existe para esa cultura/código se conserva lo que trajera la respuesta
        //    (título estándar RFC 9110); nunca se deja vacío ni se filtra la clave interna.
        if (ProblemDetailsTexts.TryGetLocalized(
                status,
                ProblemDetailsTexts.UICultureOf(httpContext),
                out var localizedTitle,
                out var localizedDetail))
        {
            // El título de un status code page lo prerrellena ASP.NET con la frase estándar
            // ("Not Found") y el del 500 con su frase de plataforma: ninguno es un título
            // deliberado, así que se sustituyen por el localizado. Un título propio (distinto de
            // ambos) se respeta. En 5xx se fuerza además porque el paso 1 ya suprimió el detalle.
            if (status >= StatusCodes.Status500InternalServerError
                || string.IsNullOrWhiteSpace(problem.Title)
                || string.Equals(
                    problem.Title,
                    ReasonPhrases.GetReasonPhrase(status),
                    StringComparison.OrdinalIgnoreCase))
            {
                problem.Title = localizedTitle;
            }

            if (string.IsNullOrWhiteSpace(problem.Detail))
            {
                problem.Detail = localizedDetail;
            }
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
