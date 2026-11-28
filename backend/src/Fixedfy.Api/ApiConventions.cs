namespace Fixedfy.Api;

/// <summary>
/// Convenciones de versión y prefijo de API (AGENTS.md §4: versionado por URL <c>/api/v1</c>).
/// Los endpoints de negocio de las specs 002+ se montan sobre <see cref="V1RoutePrefix"/>.
/// </summary>
public static class ApiVersions
{
    /// <summary>Identificador de versión expuesto en <c>GET /</c> y en el documento OpenAPI.</summary>
    public const string V1 = "v1";

    /// <summary>Prefijo de ruta para controladores/minimal APIs de la versión 1.</summary>
    public const string V1RoutePrefix = "api/v1";
}

/// <summary>Etiquetas de health checks usadas para filtrar liveness y readiness.</summary>
public static class HealthTags
{
    /// <summary>Checks que consultan dependencias externas; solo para <c>/health/ready</c>.</summary>
    public const string Ready = "ready";
}
