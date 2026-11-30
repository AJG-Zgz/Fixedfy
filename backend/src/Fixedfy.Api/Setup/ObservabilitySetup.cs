using Fixedfy.Api.Logging;
using Serilog;
using Serilog.Core;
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

        // preserveStaticLogger=true (tarea 5.1): sin esto, cada host creado sustituye el
        // Log.Logger ESTÁTICO global y, con varios hosts vivos en el proceso (tests xUnit en
        // paralelo), los eventos de un host se enrutan por el logger de otro — verificado
        // empíricamente (sink vacío intermitente en suite completa, verde en ejecución aislada).
        // En producción (un host por proceso) el comportamiento es idéntico y no se secuestra el
        // estático para librerías hospedadas.
        builder.Host.UseSerilog((context, services, configuration) =>
        {
            configuration
                // builder.Configuration (no context.Configuration): en hosting mínimo el contexto
                // del IHostBuilder NO incluye las fuentes añadidas por WebApplicationFactory
                // (verificado en 5.1: los overrides de test no llegaban al ReadFrom y los eventos
                // Information del request-logging quedaban filtrados). builder.Configuration es la
                // misma instancia mutable que el host usa al Build: appsettings + env + test.
                .ReadFrom.Configuration(builder.Configuration)
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .Enrich.With(new CorrelationEnricher(services.GetRequiredService<IHttpContextAccessor>()))
                .WriteTo.Console(new CompactJsonFormatter());

            // Punto de extensión de observabilidad (tarea 5.1, plan §8): cualquier ILogEventSink
            // registrado en DI se acopla a la tubería REAL (el sink de memoria anti-PII de los
            // tests verifica exactamente esta composición, no un clon). En producción la
            // colección está vacía: coste cero, sin hooks de producto ni paquetes nuevos.
            foreach (var testSink in services.GetServices<ILogEventSink>())
            {
                configuration.WriteTo.Sink(testSink, LogEventLevel.Verbose);
            }
        }, preserveStaticLogger: true);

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
