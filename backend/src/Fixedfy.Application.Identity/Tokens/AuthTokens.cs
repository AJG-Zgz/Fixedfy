namespace Fixedfy.Application.Identity.Tokens;

/// <summary>
/// Resultado de un login/refresh exitoso. El refresh token solo viaja en cookie httpOnly.
/// <see cref="PasswordChangeRequired"/> alimenta la respuesta `password-change-required` (kebab-case,
/// spec 003 §5) y el gate de primer cambio de contraseña de Api (T5).
/// </summary>
public sealed record AuthTokens(
    Guid UserId,
    Guid TenantId,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    bool PasswordChangeRequired = false);
