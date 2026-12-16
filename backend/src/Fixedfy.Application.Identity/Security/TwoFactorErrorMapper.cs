using Fixedfy.Domain.Common;

namespace Fixedfy.Application.Identity.Security;

/// <summary>
/// Traducción ÚNICA de los códigos de error de DOMINIO de 2FA
/// (<c>User.TwoFactor*</c>, <c>User.InvalidRecoveryCode</c>…) a los errores de Application
/// (<see cref="AuthErrors"/>) que Api mapea a ProblemDetails (BE-04). Los handlers de 2FA
/// devuelven SIEMPRE el error traducido, nunca el crudo de dominio: así los códigos del contrato
/// (kebab-case en Api) tienen una sola fuente.
/// </summary>
public static class TwoFactorErrorMapper
{
    public static Error Map(Error domainError) => domainError.Code switch
    {
        "User.TwoFactorAlreadyEnabled" => AuthErrors.TwoFactorAlreadyEnabled,
        "User.TwoFactorNotPending" => AuthErrors.TwoFactorNotPending,
        "User.TwoFactorNotEnabled" => AuthErrors.TwoFactorNotEnabled,
        "User.TwoFactorMandatory" => AuthErrors.TwoFactorMandatory,
        "User.TwoFactorLocked" => AuthErrors.TwoFactorLocked,
        "User.TwoFactorChallengeNotFound" => AuthErrors.TwoFactorTokenInvalid,
        "User.InvalidRecoveryCode" => AuthErrors.TwoFactorCodeInvalid,
        "User.NoRecoveryCodes" => AuthErrors.TwoFactorCodeInvalid,
        "User.EmptyRecoveryCodeHash" => AuthErrors.TwoFactorCodeInvalid,
        "User.DuplicateRecoveryCodeHash" => AuthErrors.TwoFactorCodeInvalid,
        "User.EmptyTwoFactorSecret" => AuthErrors.TwoFactorNotPending,
        "User.InvalidChallengeTtl" => AuthErrors.TwoFactorTokenInvalid,
        // Errores desconocidos viajan intactos (fail-closed: el contrato no inventa códigos).
        _ => domainError
    };
}
