using Fixedfy.Api.Authorization;
using Fixedfy.Application.Identity.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Composición de AUTORIZACIÓN por permisos (spec 003, D5/C-01/H6). Las políticas del catálogo
/// <see cref="Permissions"/> se evalúan POR PETICIÓN contra la membership en BD
/// (<see cref="TenancyAuthorizationHandler"/> con el snapshot único H12); los claims del token
/// solo aportan identidad (<c>sub</c>, <c>tenant_id</c>), jamás permisos.
/// </summary>
/// <remarks>
/// <para>
/// <b>Negación por defecto estructural (C-01)</b>: la <b>fallback policy</b> del host exige
/// autenticación y añade <see cref="DefaultDenyRequirement"/>, que ningún handler satisface — un
/// endpoint autenticado SIN política explícita (ni metadata de exención) queda denegado a nivel
/// de pipeline. Por eso todo endpoint deliberadamente anónimo declara
/// <c>.AllowAnonymous()</c> explícito (health, login, refresh, provisioning y los seams de
/// prueba): la omisión es el defecto, no la excepción.
/// </para>
/// <para>
/// <b>Gate del primer cambio de contraseña (H6)</b>: la política <see cref="AuthenticatedPolicy"/>
/// y TODAS las políticas de permiso añaden <see cref="PasswordChangeGateRequirement"/> (deniega con
/// <c>403 PasswordChangeRequired</c> salvo exención por metadata en
/// <c>me/change-password</c>, <c>auth/refresh</c>, <c>auth/logout</c>) y
/// <see cref="ActiveMembershipRequirement"/> (membership usable resuelta de BD: Active/Invited en
/// organización activa).
/// </para>
/// <para>
/// <b>Gate de 2FA obligatoria (spec 004, D1/D7/H-03/H-12)</b>: esas mismas políticas añaden
/// <see cref="TwoFactorGateRequirement"/> (deniega con <c>403 TwoFactorRequired</c> a un
/// TenantAdmin activo sin 2FA, según el snapshot de BD por petición), con exención por metadata
/// PROPIA <see cref="SkipTwoFactorGateMetadata"/> según la matriz S-01 (ver
/// <see cref="SkipTwoFactorGateMetadata"/>). La precedencia password &gt; 2FA la fija
/// <see cref="TenancyAuthorizationState.RecordFailure"/>.
/// </para>
/// </remarks>
public static class AuthorizationSetup
{
    /// <summary>
    /// Política "autenticado + membership usable + gate" para los endpoints autenticados SIN
    /// permiso de negocio (logout, cambio de contraseña propia). El gate se exime por metadata
    /// en los tres endpoints de la H6.
    /// </summary>
    public const string AuthenticatedPolicy = "Authenticated";

    public static IServiceCollection AddFixedfyAuthorization(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // SCOPED: resuelve el snapshot de membership (servicio scoped con DbContext) por petición;
        // un singleton no puede consumir servicios scoped (validación del contenedor).
        services.AddScoped<IAuthorizationHandler, TenancyAuthorizationHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, TenancyAuthorizationResultHandler>();

        var builder = services.AddAuthorizationBuilder();

        // C-01: fallback DENEGADO por defecto — SOLO el requirement no-satisfacible, SIN
        // RequireAuthenticatedUser: con este último, AuthorizationMiddleware aplicaría el
        // fallback también a las peticiones SIN endpoint (rutas no mapeadas ⇒ 404 natural;
        // swagger.json en Development ⇒ middleware puro) y las convertiría en challenge 401
        // (comportamiento verificado: el 404 del contrato de 001 se perdía). El requisito de
        // autenticación de los endpoints sin política lo aporta el propio handler tenancy.
        builder.SetFallbackPolicy(new AuthorizationPolicyBuilder()
            .AddRequirements(new DefaultDenyRequirement())
            .Build());

        builder.AddPolicy(AuthenticatedPolicy, BuildAuthenticatedPolicy());

        // Catálogo COMPLETO de permisos (spec §2): aunque algunos no tengan endpoint todavía
        // (Incident:*, Report:View, Tenant:Configure), registrarlo evita que una política de
        // nombre parecido sea inventada más tarde con otra semántica.
        foreach (var permission in Permissions.All)
        {
            builder.AddPolicy(permission, BuildPermissionPolicy(permission));
        }

        return services;
    }

    // Spec 004 (H-12): el gate de 2FA obligatoria va en AMBAS políticas — un TenantAdmin activo
    // sin 2FA queda bloqueado tanto en los endpoints "solo autenticados" (export, me/2fa/*) como
    // en los de permiso (/users y todo el negocio), con las exenciones de la matriz H-03/S-01 por
    // metadata (SkipTwoFactorGate / SkipPasswordChangeGate).
    private static AuthorizationPolicy BuildAuthenticatedPolicy() => new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .AddRequirements(
            new ActiveMembershipRequirement(),
            new PasswordChangeGateRequirement(),
            new TwoFactorGateRequirement())
        .Build();

    private static AuthorizationPolicy BuildPermissionPolicy(string permission) => new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .AddRequirements(
            new ActiveMembershipRequirement(),
            new PasswordChangeGateRequirement(),
            new TwoFactorGateRequirement(),
            new PermissionRequirement(permission))
        .Build();
}
