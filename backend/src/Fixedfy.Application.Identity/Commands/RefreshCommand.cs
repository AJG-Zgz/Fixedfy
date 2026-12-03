using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.Events;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>Rotación de refresh token (spec 002, requirement «Refresh token rotativo»).</summary>
public sealed record RefreshCommand(
    string RefreshToken,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<AuthTokens>>;

public sealed class RefreshCommandValidator : AbstractValidator<RefreshCommand>
{
    public RefreshCommandValidator()
    {
        // Sin regla de presencia: un refresh token ausente NO es un fallo de forma, es un resultado
        // de autenticación (AuthErrors.MissingRefreshToken → 401) y el handler lo resuelve antes de
        // tocar el almacén. Si se validara aquí, el endpoint devolvería 400 y rompería el contrato
        // del escenario «Refresh sin cookie» (spec 002, tarea 3.1).
    }
}

public sealed class RefreshCommandHandler(
    IRefreshTokenStore refreshTokens,
    IJwtTokenGenerator jwtTokenGenerator,
    IUserRepository users,
    IDateTimeProvider clock,
    IPublisher publisher,
    IOptions<AuthOptions> options) : IRequestHandler<RefreshCommand, Result<AuthTokens>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<AuthTokens>> Handle(RefreshCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Result.Failure<AuthTokens>(AuthErrors.MissingRefreshToken);
        }

        var now = clock.UtcNow;
        var tokenHash = RefreshTokenSecret.Hash(request.RefreshToken);
        var current = await refreshTokens.FindByHashAsync(tokenHash, cancellationToken);

        if (current is null)
        {
            return Result.Failure<AuthTokens>(AuthErrors.InvalidRefreshToken);
        }

        // Reuso: un token ya revocado/rotado que vuelve a presentarse ⇒ revocación en cascada.
        if (current.IsRevoked)
        {
            await refreshTokens.RevokeAllForUserAsync(current.UserId, "TokenReused", cancellationToken);
            await refreshTokens.SaveChangesAsync(cancellationToken);

            await publisher.Publish(
                new TokenReused(current.UserId, current.TenantId, request.IpAddress ?? "unknown", now),
                cancellationToken);

            return Result.Failure<AuthTokens>(AuthErrors.TokenReused);
        }

        if (current.IsExpired(clock))
        {
            return Result.Failure<AuthTokens>(AuthErrors.RefreshExpired);
        }

        var user = await users.GetByIdAsync(current.UserId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            return Result.Failure<AuthTokens>(AuthErrors.InvalidRefreshToken);
        }

        current.Revoke("Rotated", clock);

        var newSecret = RefreshTokenSecret.Create();
        var next = RefreshToken.Create(
            current.UserId,
            current.TenantId,
            RefreshTokenSecret.Hash(newSecret),
            previousTokenHash: current.TokenHash,
            expiresAt: now.AddDays(_options.RefreshTokenDays),
            clock,
            request.IpAddress,
            request.UserAgent);

        await refreshTokens.AddAsync(next, cancellationToken);
        await refreshTokens.SaveChangesAsync(cancellationToken);

        var accessToken = jwtTokenGenerator.GenerateAccessToken(current.UserId, current.TenantId, now);

        await publisher.Publish(
            new TokenRefreshed(current.UserId, current.TenantId, request.IpAddress ?? "unknown", now),
            cancellationToken);

        return Result.Success(new AuthTokens(
            current.UserId,
            current.TenantId,
            accessToken.Token,
            accessToken.ExpiresAt,
            newSecret,
            next.ExpiresAt));
    }
}
