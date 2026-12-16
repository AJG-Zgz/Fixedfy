namespace Fixedfy.Application.Identity.Tokens;

/// <summary>
/// Resultado de un login/refresh exitoso. El refresh token solo viaja en cookie httpOnly.
/// <see cref="PasswordChangeRequired"/> alimenta la respuesta `password-change-required` (kebab-case,
/// spec 003 §5) y el gate de primer cambio de contraseña de Api (T5).
/// <para>
/// <b>Spec 004 (H-05)</b>: los tres campos nuevos son OPCIONALES (defaults) para no romper a los
/// consumidores posicionales existentes (Api/refresh/tests). En la rama 2FA del login el comando
/// devuelve <c>TwoFactorRequired=true</c> + <c>TwoFactorToken</c> (opaco, de un solo propósito,
/// mostrar solo al cliente; JAMÁS se registra en logs/auditoría) + <c>ChallengeExpiresIn</c>
/// (segundos), con access/refresh tokens VACÍOS: la sesión real se emite en
/// <c>VerifyTwoFactorCommand</c> con el mismo <see cref="SessionIssuer"/>. En el flujo normal los
/// tres quedan en sus defaults (<c>two-factor-required: false</c> en el cuerpo previo, spec §5).
/// </para>
/// </summary>
public sealed record AuthTokens(
    Guid UserId,
    Guid TenantId,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    bool PasswordChangeRequired = false,
    bool TwoFactorRequired = false,
    string? TwoFactorToken = null,
    int ChallengeExpiresIn = 0);
