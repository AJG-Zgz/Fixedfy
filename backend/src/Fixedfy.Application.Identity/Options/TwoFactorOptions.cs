namespace Fixedfy.Application.Identity.Options;

/// <summary>
/// Configuración del gate de 2FA (spec 004, D8/H-11). El flag alimenta EXCLUSIVAMENTE el cálculo
/// de <c>TwoFactorRequired</c> del snapshot por petición (ver
/// <c>TwoFactorGateEvaluator</c>); NUNCA modifica la regla de dominio
/// <c>User.TwoFactorMandatory</c>, que no depende de configuración.
/// </summary>
/// <remarks>
/// Binding real (<c>Identity:TwoFactor</c>) en BE-03/BE-04 (appsettings: default
/// <c>true</c>; <c>appsettings.Development.json</c> lo pone <c>false</c> para que el seed
/// <c>admin@fixedfy.test</c> siga operativo y el quickstart no se rompa).
/// </remarks>
public sealed class TwoFactorOptions
{
    public const string SectionName = "Identity:TwoFactor";

    /// <summary>
    /// ¿Se exige 2FA a los <c>TenantAdmin</c> activos (gate 403 TwoFactorRequired)? Default
    /// <c>true</c> (fail-closed); Development lo desactiva (D8).
    /// </summary>
    public bool EnforceForTenantAdmin { get; set; } = true;
}
