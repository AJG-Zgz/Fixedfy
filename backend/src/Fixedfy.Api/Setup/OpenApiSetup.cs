using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Contrato OpenAPI (Swashbuckle 6.x). Solo se expone en Development: en producción la UI y el
/// documento no se mapean y devuelven 404 (spec 001 §4, capability <c>api-foundation</c>).
/// </summary>
public static class OpenApiSetup
{
    /// <summary>Ruta del documento v1, usada también por el api-client generado (web/móvil).</summary>
    public const string DocumentPath = "/swagger/" + ApiVersions.V1 + "/swagger.json";

    /// <summary>
    /// Registra el explorador de endpoints y el documento <c>v1</c>.
    /// </summary>
    /// <remarks>
    /// El documento declara <c>info.version = "v1"</c>. La convención de prefijo <c>/api/v1</c>
    /// queda documentada en la descripción y en <see cref="ApiVersions.V1RoutePrefix"/>: en spec
    /// 001 (decisión P1) todavía no existen endpoints de negocio que versionar, así que no se
    /// inventan rutas.
    /// </remarks>
    public static IServiceCollection AddFixedfyOpenApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(Configure);
        return services;
    }

    /// <summary>Documento y UI de Swagger. Llamar solo en Development.</summary>
    public static WebApplication UseFixedfyOpenApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseSwagger();
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint(DocumentPath, $"Fixedfy API {ApiVersions.V1}");
            options.DocumentTitle = "Fixedfy API";
        });

        return app;
    }

    private static void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc(ApiVersions.V1, new OpenApiInfo
        {
            Title = "Fixedfy API",
            Version = ApiVersions.V1,
            Description =
                "API de Fixedfy. Convenciones: versionado por URL /" + ApiVersions.V1RoutePrefix +
                ", JSON kebab-case y errores RFC 7807 (application/problem+json). " +
                "Los endpoints operativos (GET /, /health/live, /health/ready) son anónimos.",
        });
    }
}
