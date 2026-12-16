using Fixedfy.Application.Identity.Ports;

namespace Fixedfy.Api.Tenancy;

/// <summary>
/// Adaptador Api del puerto <see cref="IIpContext"/> (spec 004, S-02): snapshot de IP/User-Agent de
/// la petición ACTUAL para la auditoría de Application. Application no accede a HttpContext (guard
/// de capas); aquí se resuelve con <see cref="IHttpContextAccessor"/>, que los comandos de
/// login/refresh/2FA ya reciben como parámetros con preferencia (este puerto es el REPLEGADO para
/// los comandos que no los llevan, p. ej. el tick de retención, que queda NULL a propósito).
/// </summary>
/// <remarks>
/// Fuera de una petición (background jobs) <see cref="IHttpContextAccessor.HttpContext"/> es null ⇒
/// snapshot vacío (sin inventar valores). Minimización RGPD (S-02): el User-Agent se trunca a la
/// longitud de la columna <c>AuditLogs.UserAgent</c> (512, CO-011) y solo se captura para entradas
/// nuevas; el export devuelve null para históricos.
/// </remarks>
internal sealed class HttpContextIpContext(IHttpContextAccessor accessor) : IIpContext
{
    public const int MaxUserAgentLength = 512;

    public AuditRequestContext Snapshot
    {
        get
        {
            var httpContext = accessor.HttpContext;
            if (httpContext is null)
            {
                return new AuditRequestContext(null, null);
            }

            return new AuditRequestContext(
                Ip(httpContext),
                UserAgent(httpContext));
        }
    }

    /// <summary>IP remota de la petición (o null; nunca una cabecera sin lista de confianza).</summary>
    internal static string? Ip(HttpContext httpContext)
        => httpContext.Connection.RemoteIpAddress?.ToString();

    /// <summary>User-Agent truncado EN ORIGEN a la longitud de la columna de auditoría (CO-011).</summary>
    internal static string? UserAgent(HttpContext httpContext)
    {
        var userAgent = httpContext.Request.Headers.UserAgent.ToString();
        if (userAgent.Length > MaxUserAgentLength)
        {
            userAgent = userAgent[..MaxUserAgentLength];
        }

        return string.IsNullOrWhiteSpace(userAgent) ? null : userAgent;
    }
}
