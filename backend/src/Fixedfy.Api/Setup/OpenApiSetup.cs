using Microsoft.AspNetCore.Authorization;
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

    /// <summary>Identificador del esquema de seguridad Bearer (JWT) en el documento.</summary>
    public const string BearerSchemeName = "Bearer";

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
                "Los endpoints operativos (GET /, /health/live, /health/ready) son anónimos. " +
                "Los endpoints protegidos usan Bearer JWT; login y refresh son anónimos.",
        });

        // Esquema Bearer para el api-client generado (web/móvil). El requisito se añade por
        // operación EXCEPTO a las marcadas AllowAnonymous (login/refresh y GET /), de modo que la
        // documentación no exija token donde el contrato no lo pide (tarea 3.2).
        options.AddSecurityDefinition(BearerSchemeName, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Name = "Authorization",
            Description = "Access token RS256 obtenido en POST /api/v1/auth/login o /refresh.",
        });

        options.OperationFilter<BearerSecurityOperationFilter>();
    }

    /// <summary>
    /// Marca con el requisito Bearer SOLO las operaciones que declaran autorización. En minimal APIs
    /// <c>.RequireAuthorization()</c> deja un <see cref="IAuthorizeData"/> en los metadatos y
    /// <c>.AllowAnonymous()</c> un <see cref="IAllowAnonymous"/>: ambos se consultan aquí, sin
    /// replicar una lista de rutas (health, metadatos y login/refresh quedan fuera del requisito).
    /// </summary>
    private sealed class BearerSecurityOperationFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(context);

            var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
            if (metadata.OfType<IAllowAnonymous>().Any() || !metadata.OfType<IAuthorizeData>().Any())
            {
                return;
            }

            operation.Security =
            [
                new OpenApiSecurityRequirement
                {
                    [new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference
                        {
                            Type = ReferenceType.SecurityScheme,
                            Id = BearerSchemeName,
                        },
                    }] = Array.Empty<string>(),
                },
            ];
        }
    }
}
