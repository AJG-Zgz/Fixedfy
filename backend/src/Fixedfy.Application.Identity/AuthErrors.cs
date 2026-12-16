using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Identity;

/// <summary>
/// Códigos de error del contexto Identity (spec 002). Los usa la API para mapear
/// <c>Result</c> fallidos a <c>ProblemDetails</c> con la extensión <c>code</c>.
/// </summary>
public static class AuthErrors
{
    public static readonly Error InvalidCredentials =
        new("Auth.InvalidCredentials", "Invalid email or password");

    public static readonly Error AccountLocked =
        new("Auth.AccountLocked", "Account is locked due to too many failed attempts");

    public static readonly Error RateLimitExceeded =
        new("Auth.RateLimitExceeded", "Too many login attempts");

    public static readonly Error RateLimiterUnavailable =
        new("Auth.RateLimiterUnavailable", "Authentication temporarily unavailable");

    public static readonly Error MissingRefreshToken =
        new("Auth.MissingRefreshToken", "Refresh token is required");

    public static readonly Error InvalidRefreshToken =
        new("Auth.InvalidRefreshToken", "Refresh token is invalid");

    public static readonly Error RefreshExpired =
        new("Auth.RefreshExpired", "Refresh token has expired");

    public static readonly Error TokenReused =
        new("Auth.TokenReused", "Refresh token reuse detected");

    public static readonly Error NoActiveMembership =
        new("Auth.NoActiveMembership", "User has no active organization membership");

    // ------------------------------------------------------------------ Spec 004 (2FA y privacidad)
    //
    // Los códigos nuevos van con el prefijo "Auth." (BE-04 extiende el mapa de Api a
    // ProblemDetails; el serializador aplica kebab-case). Ninguno revela existencias: los
    // 401 del challenge son uniformes (usado/expirado/ajeno ⇒ TwoFactorTokenInvalid, sin oráculo).

    /// <summary>El gate de Api responde 403 con este código para un TenantAdmin activo sin 2FA (D1).</summary>
    public static readonly Error TwoFactorRequired =
        new("Auth.TwoFactorRequired", "Two-factor authentication must be enabled");

    /// <summary>H-11: un TenantAdmin no puede desactivar su 2FA (la regla vive en Domain; el flag D8 solo alimenta el gate).</summary>
    public static readonly Error TwoFactorMandatory =
        new("Auth.TwoFactorMandatory", "Two-factor authentication cannot be disabled for tenant administrators");

    /// <summary>US-1: ya habilitado; para re-enrolar hay que desactivar primero (409).</summary>
    public static readonly Error TwoFactorAlreadyEnabled =
        new("Auth.TwoFactorAlreadyEnabled", "Two-factor authentication is already enabled");

    /// <summary>US-1: no hay enrolamiento pendiente que confirmar (409).</summary>
    public static readonly Error TwoFactorNotPending =
        new("Auth.TwoFactorNotPending", "There is no pending two-factor enrollment");

    /// <summary>US-4/US-5: el 2FA no está habilitado (409).</summary>
    public static readonly Error TwoFactorNotEnabled =
        new("Auth.TwoFactorNotEnabled", "Two-factor authentication is not enabled");

    /// <summary>US-2: 401 IDÉNTICO para challenge desconocido, ajeno, ya consumido o expirado (sin oráculo).</summary>
    public static readonly Error TwoFactorTokenInvalid =
        new("Auth.TwoFactorTokenInvalid", "The two-factor challenge token is invalid");

    /// <summary>US-1/US-2/US-4/US-5: código TOTP o de recuperación incorrecto (400).</summary>
    public static readonly Error TwoFactorCodeInvalid =
        new("Auth.TwoFactorCodeInvalid", "The verification code is invalid");

    /// <summary>US-2: 5 fallos de verificación inutilizan el challenge (403).</summary>
    public static readonly Error TwoFactorLocked =
        new("Auth.TwoFactorLocked", "The two-factor challenge is locked after too many failed attempts");
}
