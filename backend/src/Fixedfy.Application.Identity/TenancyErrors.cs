using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Identity;

/// <summary>
/// Códigos de error del contexto Identity &amp; Tenancy (spec 003). Los usa la API (T5) para mapear
/// <c>Result</c> fallidos a <c>ProblemDetails</c> con la extensión <c>code</c> y localización
/// ES/EN. Los errores de FORMA e invariantes de dominio (VOs <c>Slug</c>/<c>Password</c>,
/// transiciones de <c>Membership</c>) viajan con sus códigos de dominio originales
/// (<c>Slug.*</c>, <c>Password.*</c>, <c>Membership.*</c>, <c>Organization.*</c>): fuente única.
/// </summary>
public static class TenancyErrors
{
    /// <summary>Slug ya registrado o tomado por carrera (409; sin datos de la otra organización).</summary>
    public static readonly Error SlugTaken =
        new("Tenancy.SlugTaken", "The organization slug is already taken");

    /// <summary>
    /// Email no disponible (409 genérico, F-01): mismo código si el email ya es miembro de esta
    /// organización, de otra, o simplemente usuario existente — nunca se revela la causa.
    /// </summary>
    public static readonly Error EmailNotAvailable =
        new("Tenancy.EmailNotAvailable", "This email address cannot be used");

    /// <summary>Sin permiso para la operación (403; política no satisfecha, US-4).</summary>
    public static readonly Error Forbidden =
        new("Tenancy.Forbidden", "You do not have permission to perform this operation");

    /// <summary>Autogestión bloqueada (409; PATCH sobre sí mismo, §2 transversal).</summary>
    public static readonly Error SelfManagement =
        new("Tenancy.SelfManagement", "You cannot manage your own user account");

    /// <summary>Usuario inexistente o de otra organización (404; no filtra existencias).</summary>
    public static readonly Error UserNotFound =
        new("Tenancy.UserNotFound", "The requested user does not exist");

    /// <summary>Organización inexistente para el tenant del token (404 defensivo).</summary>
    public static readonly Error OrganizationNotFound =
        new("Tenancy.OrganizationNotFound", "The organization does not exist");

    /// <summary>Rate limit superado en provisioning/change-password (429 con Retry-After en Api).</summary>
    public static readonly Error RateLimitExceeded =
        new("Tenancy.RateLimitExceeded", "Too many attempts");

    /// <summary>Almacén del rate limiter no disponible: denegación fail-closed.</summary>
    public static readonly Error RateLimiterUnavailable =
        new("Tenancy.RateLimiterUnavailable", "Operation temporarily unavailable");

    /// <summary>
    /// Invariante de último admin activo (spec 004, US-7/H-17): el borrado self-service
    /// <c>DELETE /me</c> de un último TenantAdmin activo se rechaza con 422. REUSA el código
    /// canónico <c>Organization.LastActiveAdmin</c> de 003 a propósito: así
    /// <c>TenancyProblemWriter</c> (Api) ya lo mapea a 422 con código <c>LastActiveAdmin</c> sin
    /// cambios en Api; el mismo código sale de la raíz <c>Organization</c> si una carrera escapa
    /// al pre-chequeo (belt-and-suspenders).
    /// </summary>
    public static readonly Error LastActiveAdmin =
        new("Organization.LastActiveAdmin", "The operation would leave the organization without an active TenantAdmin");
}
