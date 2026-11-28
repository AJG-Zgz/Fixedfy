using System.Text.Json;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Convención JSON global de Fixedfy (AGENTS.md §4): kebab-case en propiedades y en claves de
/// diccionario. Se aplica a minimal APIs, controladores y a los ProblemDetails generados por la
/// plataforma, de modo que ningún contrato futuro dependa del naming del miembro C#.
/// </summary>
public static class JsonSetup
{
    /// <summary>Estrategia kebab-case usada en toda la superficie HTTP.</summary>
    public static JsonNamingPolicy Naming { get; } = JsonNamingPolicy.KebabCaseLower;

    /// <summary>
    /// Configura <c>ConfigureHttpJsonOptions</c> (minimal APIs, <c>Results.Json</c>, health y
    /// ProblemDetails) y <c>AddJsonOptions</c> (controladores MVC) con la misma convención.
    /// </summary>
    public static IMvcBuilder AddFixedfyJsonConvention(this IMvcBuilder mvcBuilder)
    {
        ArgumentNullException.ThrowIfNull(mvcBuilder);

        return mvcBuilder.AddJsonOptions(options => Apply(options.JsonSerializerOptions));
    }

    /// <summary>Aplica la convención a las opciones JSON de la tubería HTTP.</summary>
    public static IServiceCollection AddFixedfyJson(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.ConfigureHttpJsonOptions(options => Apply(options.SerializerOptions));
        return services;
    }

    private static void Apply(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = Naming;
        options.DictionaryKeyPolicy = Naming;
    }
}
