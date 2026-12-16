using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Identity;

namespace Fixedfy.Application.Identity.Tokens;

/// <summary>
/// Emisión ÚNICA de sesión de autenticación (spec 004, H-05): access token JWT + refresh token
/// rotativo. La comparten <c>LoginCommand</c> (rama sin 2FA) y <c>VerifyTwoFactorCommand</c>
/// (tras challenge válido) para que la sesión resultante sea IDÉNTICA en ambos caminos (US-2:
/// «cuerpo idéntico al login sin 2FA») y no haya divergencias de TTL/claims entre flujos.
/// </summary>
/// <remarks>
/// <para>
/// NO vacía el DbContext: el <see cref="IRefreshTokenStore.AddAsync"/> encola el INSERT y el
/// handler decide el boundary transaccional (H3: el guardado que confirma el INSERT del refresh
/// también confirma las mutaciones del agregado <c>User</c> — un único
/// <c>SaveChangesAsync</c> del repositorio por el que el handler cierre).
/// </para>
/// <para>
/// Instanciado por los handlers con sus propios puertos (misma vida que la petición); sin estado
/// propio, no es un singleton.
/// </para>
/// </remarks>
public sealed class SessionIssuer(
    IJwtTokenGenerator jwtTokenGenerator,
    IRefreshTokenStore refreshTokens,
    IDateTimeProvider clock)
{
    /// <summary>
    /// Emite access + refresh para la membership resuelta por BD en la emisión (H8: el slug del
    /// claim sale del snapshot; el tenant, de la membership — F-02).
    /// </summary>
    public async Task<AuthTokens> IssueAsync(
        User user,
        MembershipSnapshot membership,
        string? ipAddress,
        string? userAgent,
        TimeSpan refreshLifetime,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;

        var accessToken = jwtTokenGenerator.GenerateAccessToken(
            user.Id, membership.OrganizationId, membership.OrganizationSlug, now);

        var refreshSecret = RefreshTokenSecret.Create();
        var refreshToken = RefreshToken.Create(
            user.Id,
            membership.OrganizationId,
            RefreshTokenSecret.Hash(refreshSecret),
            previousTokenHash: null,
            expiresAt: now.Add(refreshLifetime),
            clock,
            ipAddress,
            userAgent);

        await refreshTokens.AddAsync(refreshToken, cancellationToken);

        return new AuthTokens(
            user.Id.Value,
            membership.OrganizationId,
            accessToken.Token,
            accessToken.ExpiresAt,
            refreshSecret,
            refreshToken.ExpiresAt,
            membership.PasswordChangeRequired,
            TwoFactorRequired: false);
    }
}
