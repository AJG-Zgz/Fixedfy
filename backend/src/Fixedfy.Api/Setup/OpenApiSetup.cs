using Fixedfy.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Any;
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
        options.SchemaFilter<TwoFactorSingleUseSchemaFilter>();
        // Spec 005 (§5): ejemplos de los cuerpos y respuestas de la taxonomía (kebab-case del
        // JsonSetup global; se cubren ambas formas de naming como en el filtro de 004).
        options.SchemaFilter<TaxonomyExamplesSchemaFilter>();
    }

    /// <summary>
    /// Spec 005 (T4, §5): documenta en el documento OpenAPI la forma de los cuerpos de la
    /// taxonomía: <c>sort-order</c> válido 1..100, <c>description</c> opcional ("" limpia), PATCH
    /// parcial con <c>null</c> = campo no presente y listas completas (activas incluidas).
    /// Ejemplos con los defaults semilla de D5 como referencia de datos (son datos del tenant,
    /// no etiquetas de UI).
    /// </summary>
    private sealed class TaxonomyExamplesSchemaFilter : ISchemaFilter
    {
        public void Apply(OpenApiSchema schema, SchemaFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(schema);
            ArgumentNullException.ThrowIfNull(context);

            switch (context.Type.Name)
            {
                case nameof(CreateCategoryRequest):
                    Annotate(schema, "Name", "Nombre visible de la categoría (1..100; trim; único por organización, sin distinguir mayúsculas)", "Hardware");
                    Annotate(schema, "Description", "Descripción opcional (≤500; cadena vacía significa sin descripción)", "Averías físicas de equipos");
                    break;
                case nameof(UpdateCategoryRequest):
                    Annotate(schema, "Name", "Nuevo nombre (recalcula la unicidad: 409 si choca); omitido = sin cambio", "Hardware");
                    Annotate(schema, "Description", "Descripción a fijar (≤500); \"\" limpia; omitida = sin cambio", "Averías físicas de equipos");
                    Annotate(schema, "IsActive", "Desactivar (false) o reactivar (true); omitido = sin cambio; nunca se borra", "true");
                    break;
                case nameof(CreatePriorityRequest):
                    Annotate(schema, "Name", "Nombre visible de la prioridad (1..100; único por organización, sin distinguir mayúsculas)", "Media");
                    Annotate(schema, "SortOrder", "Orden de presentación 1..100 (empates se rompen por nombre)", "2");
                    break;
                case nameof(UpdatePriorityRequest):
                    Annotate(schema, "Name", "Nuevo nombre (recalcula la unicidad: 409 si choca); omitido = sin cambio", "Media");
                    Annotate(schema, "SortOrder", "Nuevo orden 1..100; omitido = sin cambio", "2");
                    Annotate(schema, "IsActive", "Desactivar (false) o reactivar (true); omitido = sin cambio; nunca se borra", "true");
                    break;
                case nameof(CategoryResponse):
                    Annotate(schema, "Id", "Identificador de la categoría", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Name", "Nombre visible (dato del tenant, editable)", "Hardware");
                    Annotate(schema, "Description", "Descripción opcional del tenant", "Averías físicas de equipos");
                    Annotate(schema, "IsActive", "La lista incluye TAMBIÉN las inactivas (sin borrado físico)", "true");
                    Annotate(schema, "CreatedAt", "Alta en la organización (UTC)", "2026-12-16T10:00:00Z");
                    break;
                case nameof(PriorityResponse):
                    Annotate(schema, "Id", "Identificador de la prioridad", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Name", "Nombre visible (dato del tenant, editable)", "Media");
                    Annotate(schema, "SortOrder", "Orden de presentación 1..100", "2");
                    Annotate(schema, "IsActive", "La lista incluye TAMBIÉN las inactivas (sin borrado físico)", "true");
                    Annotate(schema, "CreatedAt", "Alta en la organización (UTC)", "2026-12-16T10:00:00Z");
                    break;
            }
        }

        private static void Annotate(OpenApiSchema schema, string propertyName, string description, string example)
        {
            // Swashbuckle genera las claves de propiedad con la política de naming aplicable;
            // se cubren la PascalCase original y la kebab-case de la convención JSON global.
            foreach (var key in new[] { propertyName, JsonSetup.Naming.ConvertName(propertyName) })
            {
                if (schema.Properties.TryGetValue(key, out var property))
                {
                    property.Description = description;
                    property.Example = new OpenApiString(example);
                }
            }
        }
    }

    /// <summary>
    /// Spec 004 (US-1/US-2, §5): documenta en el documento OpenAPI los valores de UN SOLO USO/MOSTRAR.
    /// El <c>secret</c> Base32 y la URI <c>otpauth</c> (que lo contiene) se muestran una única vez al
    /// enrolar y jamás vuelven al servidor (H-14); el <c>two-factor-token</c> es un challenge opaco de
    /// un solo propósito con TTL (la sesión real la emite <c>POST /auth/2fa/verify</c>). Las claves de
    /// recuperación (<c>recovery-codes</c>) también se muestran una sola vez: solo persisten hashes.
    /// </summary>
    private sealed class TwoFactorSingleUseSchemaFilter : ISchemaFilter
    {
        public void Apply(OpenApiSchema schema, SchemaFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(schema);
            ArgumentNullException.ThrowIfNull(context);

            var typeName = context.Type.Name;
            if (typeName != nameof(TwoFactorSetupResponse)
                && typeName != nameof(TwoFactorChallengeResponse)
                && typeName != nameof(RecoveryCodesResponse))
            {
                return;
            }

            // Swashbuckle genera las claves de propiedad con la política de naming de MVC (Pascal
            // aquí: la convención kebab vive en las opciones de HTTP); se cubren ambas formas.
            Annotate(schema, ["Secret", "secret"],
                "Secreto Base32 de 160 bits. Se muestra UNA VEZ: nunca vuelve al servidor ni se vuelve a mostrar.",
                "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP");
            Annotate(schema, ["OtpauthUri", "otpauth-uri"],
                "URI otpauth://totp para generar el QR. Contiene el secreto: de un solo uso/mostrar.",
                "otpauth://totp/Fixedfy:admin%40fixedfy.test?secret=JBSWY3DP...&issuer=Fixedfy&algorithm=SHA1&digits=6&period=30");
            Annotate(schema, ["TwoFactorToken", "two-factor-token"],
                "Challenge opaco de UN solo propósito (invalida un login nuevo) y vida limitada (expires-in). Se muestra una sola vez; jamás se registra en logs.",
                "bXktb3BhcXVlLWNoYWxsZW5nZS10b2tlbg");
            Annotate(schema, ["RecoveryCodes", "recovery-codes"],
                "Códigos de recuperación en claro: se muestran UNA VEZ y un solo uso; en el servidor solo persisten hashes.",
                "AB3DE-9KLM2, FG6HI-4NOP7, ...");
        }

        private static void Annotate(OpenApiSchema schema, string[] propertyNames, string description, string example)
        {
            foreach (var propertyName in propertyNames)
            {
                var property = schema.Properties
                    .FirstOrDefault(pair => string.Equals(pair.Key, propertyName, StringComparison.OrdinalIgnoreCase))
                    .Value;
                if (property is null)
                {
                    continue;
                }

                property.Description = description;
                property.Example = new OpenApiString(example);
            }
        }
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
