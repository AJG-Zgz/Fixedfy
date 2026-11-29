namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Rutas y marcadores del seam de pruebas <c>/__test-only</c>, definido en <c>Program.cs</c> de la
/// API pero INACTIVO salvo con <c>Testing:FaultEndpoint=true</c> y jamás en Production (spec 001
/// plan §4: el endpoint artificial no forma parte del producto; verificado por <c>Swagger_InProduction_NotFound</c>
/// y por <c>ExcludeFromDescription</c> en la documentación OpenAPI).
/// </summary>
/// <remarks>
/// El seam vive en el pipeline de la aplicación (no inyectado desde el factory) porque se verificó
/// empíricamente que <c>builder.Configure(...)</c> del <see cref="FixedfyApiFactory"/> se ejecuta
/// ANTES que <c>UseExceptionHandler</c>, y la excepción escaparía a TestServer sin ProblemDetails.
/// </remarks>
public static class TestFaultPaths
{
    /// <summary>Ruta que lanza una excepción no controlada con contenido sensible en el mensaje.</summary>
    public const string UnhandledExceptionPath = "/__test-only/unhandled";

    /// <summary>Ruta que responde con el código de estado indicado (<c>/__test-only/status/{code}</c>).</summary>
    public const string StatusPath = "/__test-only/status";

    /// <summary>
    /// Marca presente en el mensaje de la excepción simulada; NO debe aparecer nunca en la
    /// respuesta (RFC 7807 sin detalle interno). El literal se duplica a propósito del de
    /// <c>Program.cs</c> para que el test no dependa de símbolos del producto.
    /// </summary>
    public const string LeakMarker = "SENTINELA-NO-DEBE-APARECER-EN-LA-RESPUESTA";
}
