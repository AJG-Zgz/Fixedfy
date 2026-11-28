using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Fixedfy.Api.Tests.TestSupport;

/// <summary>
/// Middleware EXCLUSIVO del host de pruebas: permite provocar una excepción no controlada y
/// responder con un código de estado concreto, para verificar el pipeline RFC 7807 de extremo a
/// extremo. No forma parte del producto (spec 001 plan §4: "No incluir endpoint artificial de
/// error/validación en el producto").
/// </summary>
public sealed class TestFaultMiddleware
{
    /// <summary>Ruta que lanza una excepción no controlada.</summary>
    public const string UnhandledExceptionPath = "/__test-only/unhandled";

    /// <summary>Ruta que responde con el código de estado indicado por el test.</summary>
    public const string StatusPath = "/__test-only/status";

    /// <summary>Marca que NO debe aparecer nunca en una respuesta ni en un log accesible.</summary>
    public const string LeakMarker = "SENTINELA-NO-DEBE-APARECER-EN-LA-RESPUESTA";

    private readonly RequestDelegate _next;

    public TestFaultMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        if (path.StartsWith(UnhandledExceptionPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{LeakMarker}: fallo interno simulado (posible ruta C:\\ruta\\local y Password=secreto)");
        }

        if (path.StartsWith(StatusPath + "/", StringComparison.OrdinalIgnoreCase))
        {
            var raw = path[(StatusPath.Length + 1)..];
            if (int.TryParse(raw, out var statusCode))
            {
                context.Response.StatusCode = statusCode;
                return;
            }
        }

        await _next(context);
    }
}
