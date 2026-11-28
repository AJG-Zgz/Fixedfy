using Fixedfy.Api.Contracts;

namespace Fixedfy.Api.Endpoints;

/// <summary>
/// Endpoints operativos anónimos de spec 001 §4. Sin comandos MediatR ni validación: no aceptan
/// datos de negocio (plan §4).
/// </summary>
public static class ServiceEndpoints
{
    /// <summary>Nombre del servicio expuesto en <c>service-name</c>.</summary>
    public const string ServiceName = "fixedfy-api";

    /// <summary>URL relativa de la documentación (solo disponible en Development).</summary>
    public const string DocsUrl = "/swagger";

    /// <summary>URL relativa de readiness.</summary>
    public const string HealthUrl = "/health/ready";

    /// <summary>
    /// <c>GET /</c> → 200 con identificador del servicio y rutas de docs/salud en kebab-case.
    /// </summary>
    public static WebApplication MapServiceInfoEndpoint(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var info = new ServiceInfo(ServiceName, ApiVersions.V1, DocsUrl, HealthUrl);

        app.MapGet("/", () => Results.Ok(info))
            .AllowAnonymous()
            .WithName("ServiceInfo")
            .WithDisplayName("Información del servicio");

        return app;
    }
}
