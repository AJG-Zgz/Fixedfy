using Microsoft.AspNetCore.Http;

namespace Fixedfy.Api.Tenancy;

/// <summary>
/// Guard de integridad <c>X-Tenant-Slug</c> (tarea 3.5, delta <c>multi-tenant-foundation</c>
/// "Cabecera inconsistente con el token"). Solo cuando la petición trae la cabecera: exige un
/// token autenticado cuyo claim <c>tenant_slug</c> coincida con ella; en cualquier otro caso
/// (sin token, o slug del token distinto) la petición se rechaza con <c>403</c> sin ejecutar el
/// endpoint. Sin token que la respalde, el slug del cliente es una afirmación huérfana de
/// pertenencia a una organización y NUNCA se acepta como autoridad (AGENTS.md §15).
/// </summary>
/// <remarks>
/// <para>
/// DESVIACIÓN documentada (P1, sin BD): el delta redacta «validar la cabecera <c>X-Tenant-Slug</c>
/// contra [el tenant]», lo que sugeriría un lookup slug→OrganizationId en base de datos. En spec
/// 001 no hay tablas ni endpoints de tenancy (003 los introduce), así que la comparación autorizada
/// es claim-vs-cabecera: la única fuente confiable es el claim <c>tenant_slug</c> del token. Cuando
/// 003 añada el modelo de organización, la comprobación podrá reforzarse con el lookup real sin
/// cambiar este contrato observable (403 ante inconsistencia).
/// </para>
/// <para>
/// El 403 se emite con cuerpo vacío y <c>UseStatusCodePages()</c> (registrado antes en el pipeline)
/// lo convierte en <c>application/problem+json</c> con título localizado ES/EN — mismo camino
/// verificado en spec 001 §4 para los códigos convencionales.
/// </para>
/// </remarks>
public sealed class TenantHeaderConsistencyMiddleware(RequestDelegate next)
{
    private readonly RequestDelegate _next = next ?? throw new ArgumentNullException(nameof(next));

    /// <summary>Nombre de la cabecera vigilada (también es la clave pública del contrato).</summary>
    public const string HeaderName = JwtTenantContext.TenantSlugHeader;

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (ShouldDeny(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await _next(context);
    }

    private static bool ShouldDeny(HttpContext context)
    {
        // La cabecera solo importa si llega con valor; ausente ⇒ sin conflicto, deja pasar (la
        // resolución de tenant por claim la exige cada operación que la requiere).
        if (!context.Request.Headers.TryGetValue(HeaderName, out var provided)
            || string.IsNullOrWhiteSpace(provided))
        {
            return false;
        }

        var user = context.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            // Cabecera sin token autenticado que la respalde ⇒ inconsistencia ⇒ denegar.
            return true;
        }

        var tokenSlug = user.FindFirst(JwtTenantContext.TenantSlugClaim)?.Value;
        if (string.IsNullOrWhiteSpace(tokenSlug))
        {
            return true;
        }

        // Coincidencia exacta (ignorando mayúsculas) del claim autorizado vs. la cabecera del cliente.
        return !string.Equals(tokenSlug.Trim(), provided.ToString().Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Registro del guard de cabecera de tenant.</summary>
public static class TenantHeaderConsistencyMiddlewareExtensions
{
    /// <summary>
    /// Debe ir DESPUÉS de <c>UseStatusCodePages()</c> (para que el 403 salga como ProblemDetails)
    /// y ANTES de mapear endpoints.
    /// </summary>
    public static IApplicationBuilder UseTenantHeaderConsistency(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<TenantHeaderConsistencyMiddleware>();
    }
}
