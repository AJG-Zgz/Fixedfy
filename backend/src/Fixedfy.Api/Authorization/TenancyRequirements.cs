using Microsoft.AspNetCore.Authorization;

namespace Fixedfy.Api.Authorization;

/// <summary>
/// Requirements de autorización de tenancy (spec 003, D5/C-01/H6). Los resuelve UN ÚNICO handler
/// (<see cref="TenancyAuthorizationHandler"/>) que resuelve el snapshot de membership UNA vez por
/// petición (H12: sin caché, sin segunda lectura) y lo comparte entre todos los requirements de
/// la política.
/// </summary>
/// <remarks>
/// <para>
/// El catálogo de permisos y la decisión viven en Application
/// (<c>Fixedfy.Application.Identity.Authorization</c>): Api solo traduce la petición HTTP a
/// evaluación de política; nunca decide permisos con claims de rol (no existen).
/// </para>
/// <para>
/// La autoridad de los claims (<c>sub</c>, <c>tenant_id</c>) es el access token JWT validado;
/// ningún identificador del cuerpo/query/cabecera alimenta la autorización (AGENTS §15).
/// </para>
/// </remarks>
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

/// <summary>
/// C-01/H6: requirement del FALLBACK POLICY que NINGÚN handler satisface. Todo endpoint
/// autenticado sin política explícita queda denegado por defecto A NIVEL DE PIPELINE (fallo
/// seguro estructural: un endpoint nuevo olvidado no hereda acceso por el claim tenant_id).
/// </summary>
public sealed record DefaultDenyRequirement : IAuthorizationRequirement;

/// <summary>
/// Exige membership usable del token (snapshot resuelto de BD): Active o Invited en organización
/// activa. Los claims envejecidos NO bastan (US-4: desactivar corta al instante, D5).
/// </summary>
public sealed record ActiveMembershipRequirement : IAuthorizationRequirement;

/// <summary>
/// H6: gate del PRIMER CAMBIO DE CONTRASEÑA. Deniega con <c>403 PasswordChangeRequired</c> a
/// todo endpoint con membership <c>PasswordChangeRequired</c> salvo que el endpoint declare su
/// exención con <see cref="SkipPasswordChangeGateMetadata"/> (solo
/// <c>me/change-password</c>, <c>auth/refresh</c>, <c>auth/logout</c>).
/// </summary>
public sealed record PasswordChangeGateRequirement : IAuthorizationRequirement;

/// <summary>
/// Metadata de EXENCIÓN del gate (H6): el endpoint declara su postura; un endpoint autenticado
/// nuevo SIN esta metadata ni política queda bloqueado por el fallback (C-02: fallo seguro).
/// Se aplica mediante <see cref="SkipPasswordChangeGate"/>, jamás por ruta.
/// </summary>
public sealed class SkipPasswordChangeGateMetadata;

public static class SkipPasswordChangeGateExtensions
{
    /// <summary>Marca el endpoint como EXENTO del gate de primer cambio de contraseña (H6).</summary>
    public static TBuilder SkipPasswordChangeGate<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new SkipPasswordChangeGateMetadata());
}

/// <summary>
/// Spec 004 (D1/D7/H-03/H-12): gate de 2FA OBLIGATORIA para <c>TenantAdmin</c> activo sin 2FA.
/// Deniega con <c>403 TwoFactorRequired</c> cuando el snapshot por petición (H-04, calculado por
/// Application con el estado 2FA REAL de BD y el flag D8) marca <c>TwoFactorRequired=true</c>,
/// salvo exención por metadata (<see cref="SkipTwoFactorGateMetadata"/>). El requisito va en
/// AMBAS políticas (<c>AuthenticatedPolicy</c> y las de permiso) para que también los endpoints
/// de negocio (p. ej. <c>/users</c>) bloqueen al admin sin 2FA (H-12).
/// </summary>
/// <remarks>
/// La fuente es el snapshot de BD por petición: activar o desactivar 2FA cambia el resultado al
/// instante, sin caché ni claims envejecidos (H-04; el flag D8 vive en
/// <c>Identity:TwoFactor:EnforceForTenantAdmin</c> y solo alimenta este cálculo).
/// </remarks>
public sealed record TwoFactorGateRequirement : IAuthorizationRequirement;

/// <summary>
/// Metadata de EXENCIÓN del gate de 2FA (H-03, corregida por SEC-01/S-01): el endpoint declara su
/// postura con <see cref="SkipTwoFactorGate"/>, jamás por ruta. Matriz de exenciones (spec 004
/// US-3/S-01): <c>/me/2fa/*</c>, <c>/me/export</c> y <c>DELETE /me</c> exentos SOLO de este gate
/// (el de contraseña los sigue bloqueando con password pendiente); <c>/auth/refresh</c>,
/// <c>/auth/logout</c> y <c>/me/change-password</c> exentos de AMBOS gates. Este metadata es
/// INDEPENDIENTE de <see cref="SkipPasswordChangeGateMetadata"/>: un endpoint puede llevar uno,
/// ambos o ninguno (la omisión es el defecto, C-02).
/// </summary>
public sealed class SkipTwoFactorGateMetadata;

public static class SkipTwoFactorGateExtensions
{
    /// <summary>Marca el endpoint como EXENTO del gate de 2FA obligatoria (H-03/S-01).</summary>
    public static TBuilder SkipTwoFactorGate<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new SkipTwoFactorGateMetadata());
}
