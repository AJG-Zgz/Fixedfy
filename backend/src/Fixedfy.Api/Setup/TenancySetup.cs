using Fixedfy.Api.Tenancy;
using Fixedfy.Application.Ports;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Composición del contexto de tenant derivado del token (tarea 3.5). Api es la dueña del cableado:
/// Application define el puerto <see cref="ITenantContext"/> y aquí se conecta a la única fuente de
/// autoridad real — la identidad autenticada (claim <c>tenant_id</c>) —, nunca al cuerpo/query.
/// </summary>
public static class TenancySetup
{
    /// <summary>
    /// Registra <see cref="JwtTenantContext"/> como implementación de <see cref="ITenantContext"/>.
    /// </summary>
    /// <remarks>
    /// ORDEN OBLIGATORIO: debe componerse ANTES de <c>AddFixedfyInfrastructure</c>. Este usa
    /// <c>TryAddScoped&lt;ITenantContext, NullTenantContext&gt;</c> (defecto seguro para design-time
    /// y hosts sin JWT), y <c>TryAdd*</c> respeta el registro previo: ganando por orden en lugar de
    /// con <c>services.Replace</c> se preserva además el escenario legítimo donde un host de prueba
    /// o una spec futura registra su propio contexto sin este setup. Es la decisión que fijó el
    /// orquestador para 3.5: "host registra primero ⇒ gana".
    /// </remarks>
    public static IServiceCollection AddFixedfyTenancy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // JwtTenantContext es scoped por petición: el accessor es el puente al HttpContext actual.
        services.AddHttpContextAccessor();
        services.AddScoped<ITenantContext, JwtTenantContext>();

        return services;
    }
}
