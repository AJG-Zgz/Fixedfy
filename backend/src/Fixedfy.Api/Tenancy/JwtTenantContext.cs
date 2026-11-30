using System.Security.Claims;
using Fixedfy.Application.Ports;
using Microsoft.AspNetCore.Http;

namespace Fixedfy.Api.Tenancy;

/// <summary>
/// <see cref="ITenantContext"/> derivado del token (tarea 3.5, delta <c>multi-tenant-foundation</c>
/// "Origen confiable del contexto de tenant"). Autoridad única: el claim <c>tenant_id</c> de un
/// usuario autenticado. Nunca se lee un identificador de organización del cuerpo, de la query ni de
/// una cabecera (AGENTS.md §3 y §15).
/// </summary>
/// <remarks>
/// <para>
/// Fallo seguro: sin petición, sin identidad autenticada, sin claim o con un valor que no es Guid,
/// <see cref="TenantId"/> es <see langword="null"/>. La convención de <c>FixedfyDbContext</c>
/// traduce ese null a un filtro que no coincide con ninguna fila — jamás "todas".
/// </para>
/// <para>
/// En spec 001 todavía no hay emisión/validación JWT real (spec 002): este tipo se alimenta de
/// <see cref="HttpContext.User"/> sea cual sea el medio que lo pobló, y en los tests lo puebla el
/// esquema de autenticación de prueba del factory (<c>Fixedfy.Api.Tests</c>), producto agnóstico.
/// </para>
/// </remarks>
/// <param name="httpContextAccessor">Accesor al contexto de la petición actual.</param>
public sealed class JwtTenantContext(IHttpContextAccessor httpContextAccessor) : ITenantContext
{
    /// <summary>Claim del JWT que declara la organización (AGENTS.md §3).</summary>
    public const string TenantIdClaim = "tenant_id";

    /// <summary>Claim del JWT que declara el slug público de la organización.</summary>
    public const string TenantSlugClaim = "tenant_slug";

    /// <summary>Cabecera opcional del cliente que debe coincidir con <see cref="TenantSlugClaim"/>.</summary>
    public const string TenantSlugHeader = "X-Tenant-Slug";

    /// <inheritdoc />
    public Guid? TenantId
    {
        get
        {
            var user = httpContextAccessor.HttpContext?.User;

            // Un claim sin identidad autenticada NO es autoridad: autenticación ≠ autorización,
            // y aquí ni siquiera hay autenticación.
            if (user?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            return TryReadTenantId(user);
        }
    }

    private static Guid? TryReadTenantId(ClaimsPrincipal user)
    {
        var raw = user.FindFirst(TenantIdClaim)?.Value;
        return Guid.TryParse(raw, out var tenantId) ? tenantId : null;
    }
}
