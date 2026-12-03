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
}
