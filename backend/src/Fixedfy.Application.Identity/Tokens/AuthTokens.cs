namespace Fixedfy.Application.Identity.Tokens;

/// <summary>Resultado de un login/refresh exitoso. El refresh token solo viaja en cookie httpOnly.</summary>
public sealed record AuthTokens(
    Guid UserId,
    Guid TenantId,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt);
