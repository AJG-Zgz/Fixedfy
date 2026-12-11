using Fixedfy.Api.Health;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Registro y mapeo de los endpoints de salud (spec 001 §4, capability <c>api-foundation</c>).
/// </summary>
public static class HealthSetup
{
    /// <summary>Ruta de liveness: no consulta dependencias.</summary>
    public const string LivePath = "/health/live";

    /// <summary>Ruta de readiness: evalúa base de datos y almacenamiento.</summary>
    public const string ReadyPath = "/health/ready";

    /// <summary>
    /// Tiempo máximo por check. Acota el peor caso del health check frente a dependencias lentas
    /// para que el probe no monopolice el pool de solicitudes.
    /// </summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Registra los checks de <c>database</c> y <c>storage</c> etiquetados como <c>ready</c>, con
    /// fallo no crítico (<see cref="HealthStatus.Degraded"/>) y timeout acotado.
    /// </summary>
    public static IHealthChecksBuilder AddFixedfyHealthChecks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>(
                DatabaseHealthCheck.CheckName,
                failureStatus: HealthStatus.Degraded,
                tags: [HealthTags.Ready],
                timeout: CheckTimeout)
            .AddCheck<StorageHealthCheck>(
                StorageHealthCheck.CheckName,
                failureStatus: HealthStatus.Degraded,
                tags: [HealthTags.Ready],
                timeout: CheckTimeout);
    }

    /// <summary>
    /// Expone <c>/health/live</c> sin checks y <c>/health/ready</c> con los checks de dependencias.
    /// Ambos usan el writer de contrato: nunca descripciones, datos ni stack traces.
    /// </summary>
    public static WebApplication MapFixedfyHealthEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapHealthChecks(LivePath, new HealthCheckOptions
        {
            // Liveness: deliberadamente vacío. Un fallo de BD o storage no debe reiniciar el pod.
            Predicate = _ => false,
            ResponseWriter = HealthContractResponseWriter.WriteAsync,

            // .NET 8: mapeo explícito por HealthStatus (no existe StatusCodes hasta .NET 9).
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
        })
        // C-01 (spec 003): la fallback policy del host deniega por defecto; los probes de
        // salud son deliberadamente anónimos (contrato 001) y lo DECLARAN.
        .AllowAnonymous();

        app.MapHealthChecks(ReadyPath, new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(HealthTags.Ready),
            ResponseWriter = HealthContractResponseWriter.WriteAsync,
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
        })
        // C-01 (spec 003): ver AllowAnonymous del liveness.
        .AllowAnonymous();

        return app;
    }
}
