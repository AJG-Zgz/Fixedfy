using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fixedfy.Api.Health;

/// <summary>
/// Serializador del contrato de salud de spec 001 §4:
/// <c>{ "status": "healthy|degraded", "checks": { "database": "...", "storage": "..." } }</c>
/// con <c>Content-Type: application/health+json</c>.
/// </summary>
/// <remarks>
/// Sustituye al writer por defecto de <c>MapHealthChecks</c>, que incluiría <c>description</c>,
/// <c>data</c> y <c>duration</c>: los mensajes de excepción de los proveedores pueden contener
/// cadenas de conexión o rutas locales (OWASP: errores sin exposición de información interna).
/// Aquí solo se emiten cadenas del dominio del protocolo (<c>healthy</c>/<c>degraded</c>).
/// </remarks>
public static class HealthContractResponseWriter
{
    /// <summary>MIME del contrato de salud (spec 001 §4).</summary>
    public const string ContentType = "application/health+json";

    internal const string HealthyWord = "healthy";
    internal const string DegradedWord = "degraded";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.KebabCaseLower,
    };

    /// <summary>
    /// Escribe el cuerpo y fija el código HTTP: 200 si todo está operativo, 503 en otro caso.
    /// </summary>
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(report);

        var isHealthy = report.Status == HealthStatus.Healthy;

        // La forma de "checks" es un mapa nombre->estado, no un array (contrato de spec 001).
        // En liveness no hay checks: se omite la propiedad para respetar {"status":"healthy"}.
        Dictionary<string, string>? checks = report.Entries.Count > 0
            ? new Dictionary<string, string>(report.Entries.Count, StringComparer.Ordinal)
            : null;

        if (checks is not null)
        {
            foreach (var entry in report.Entries)
            {
                checks[entry.Key] = ToContractStatus(entry.Value.Status);
            }
        }

        var payload = new HealthContract(isHealthy ? HealthyWord : DegradedWord, checks);

        context.Response.StatusCode = isHealthy
            ? StatusCodes.Status200OK
            : StatusCodes.Status503ServiceUnavailable;
        context.Response.ContentType = ContentType;

        var json = JsonSerializer.Serialize(payload, SerializerOptions);
        return context.Response.WriteAsync(json, Encoding.UTF8, context.Response.HttpContext.RequestAborted);
    }

    /// <summary>
    /// Colapsa <see cref="HealthStatus"/> en las dos palabras del contrato. <c>Unhealthy</c> se
    /// reporta como <c>degraded</c>: readiness solo comunica "listo / no listo".
    /// </summary>
    internal static string ToContractStatus(HealthStatus status)
        => status == HealthStatus.Healthy ? HealthyWord : DegradedWord;

    private sealed record HealthContract(
        string Status,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyDictionary<string, string>? Checks = null);
}
