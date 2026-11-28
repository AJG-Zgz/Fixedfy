using System.Diagnostics;
using System.Text.RegularExpressions;
using Serilog.Context;

namespace Fixedfy.Api.Middleware;

/// <summary>
/// Correlación request-response (capability <c>observability</c>): toda respuesta lleva
/// <c>X-Trace-Id</c> y ese mismo identificador enriquece los logs de la petición.
/// </summary>
/// <remarks>
/// Reutiliza el <c>Activity.Current.TraceId</c> de ASP.NET Core (que ya propaga
/// <c>traceparent</c>); si el cliente envía <c>X-Trace-Id</c> se acepta solo si cumple el formato
/// estricto, para impedir inyección de cabeceras/líneas de log y trazas sobredimensionadas.
/// La cabecera se registra con <c>RegisterOnStarting</c> porque el manejador de excepciones limpia
/// la respuesta antes de escribir el ProblemDetails.
/// </remarks>
public sealed partial class TraceCorrelationMiddleware
{
    /// <summary>Cabecera de correlación expuesta a clientes y proxies.</summary>
    public const string HeaderName = "X-Trace-Id";

    /// <summary>Clave en <c>HttpContext.Items</c> para leer el traza desde otros componentes.</summary>
    public const string ItemKey = "Fixedfy.TraceId";

    private const int MaxIncomingLength = 64;

    private readonly RequestDelegate _next;

    [GeneratedRegex("^[0-9a-fA-F-]{16,64}$")]
    private static partial Regex TraceIdPattern();

    public TraceCorrelationMiddleware(RequestDelegate next)
        => _next = next ?? throw new ArgumentNullException(nameof(next));

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var traceId = ResolveTraceId(context);
        context.Items[ItemKey] = traceId;

        // Se fija antes de continuar: debe estar presente también en respuestas de error.
        // Si un middleware interno limpia la respuesta (UseExceptionHandler), ProblemDetailsSetup
        // vuelve a añadirlo y aquí se reafirma al salir del pipeline.
        if (!context.Response.HasStarted)
        {
            context.Response.Headers[HeaderName] = traceId;
        }

        try
        {
            using (LogContext.PushProperty("traceId", traceId))
            {
                await _next(context).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!context.Response.HasStarted && context.Response.Headers[HeaderName].Count == 0)
            {
                context.Response.Headers[HeaderName] = traceId;
            }
        }
    }

    private static string ResolveTraceId(HttpContext context)
    {
        var incoming = context.Request.Headers[HeaderName].ToString();
        if (incoming.Length is > 0 and <= MaxIncomingLength && TraceIdPattern().IsMatch(incoming))
        {
            return incoming;
        }

        var activityTraceId = Activity.Current?.TraceId;
        if (activityTraceId is not null && activityTraceId.Value != default)
        {
            return activityTraceId.Value.ToHexString();
        }

        return Guid.NewGuid().ToString("N");
    }
}

/// <summary>Registro del middleware de correlación.</summary>
public static class TraceCorrelationMiddlewareExtensions
{
    /// <summary>Debe ir el primero del pipeline para cubrir también las respuestas de error.</summary>
    public static IApplicationBuilder UseTraceCorrelation(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<TraceCorrelationMiddleware>();
    }
}
