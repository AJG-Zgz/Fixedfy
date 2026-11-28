using Fixedfy.Api.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Observabilidad (capability <c>observability</c>): logs estructurados JSON en stdout con
/// <c>traceId</c>/<c>tenantId</c>/<c>userId</c>, sin PII ni secretos (AGENTS.md §10).
/// </summary>
public static class ObservabilitySetup
{
    /// <summary>
    /// SourceContext del middleware de logging de peticiones de Serilog. Se usa en
    /// <c>appsettings.json</c> para silenciar los probes de salud sin tocar código.
    /// </summary>
    public const string RequestLoggingSourceContext = "Serilog.AspNetCore.RequestLoggingMiddleware";

    /// <summary>
    /// Sustituye los proveedores de log por Serilog con formato JSON compacto en stdout.
    /// Los niveles proceden de la sección <c>Serilog</c> de la configuración.
    /// </summary>
    public static WebApplicationBuilder AddFixedfySerilog(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Logging.ClearProviders();
        builder.Services.AddHttpContextAccessor();

        builder.Host.UseSerilog((context, services, configuration) => configuration
            .ReadFrom.Configuration(context.Configuration)
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.With(new CorrelationEnricher(services.GetRequiredService<IHttpContextAccessor>()))
            .WriteTo.Console(new CompactJsonFormatter()));

        return builder;
    }

    /// <summary>
    /// Logging de petición con plantilla fija (método, ruta de destino, status, duración).
    /// No se registran cuerpos, cabeceras de autenticación, cookies ni queries: son la superficie
    /// donde aparece PII/tokens (prohibido por capability <c>observability</c>).
    /// </summary>
    public static WebApplication UseFixedfyRequestLogging(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate =
                "HTTP {RequestMethod} {RequestPath} respondio {StatusCode} en {Elapsed:0.0} ms";

            options.EnrichDiagnosticContext = (diagnostic, httpContext) =>
            {
                diagnostic.Set("requestMethod", httpContext.Request.Method);
                diagnostic.Set("responseStatusCode", httpContext.Response.StatusCode);
            };
        });

        return app;
    }
}
