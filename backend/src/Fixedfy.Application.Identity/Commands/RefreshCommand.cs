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

            // CO-004: si la cascada pierde una carrera (otra petición revoca a la vez), el
            // resultado para esta petición sigue siendo TokenReused: nunca un 500 de concurrencia.
            if (!await TrySaveChangesAsync(cancellationToken))
            {
                return Result.Failure<AuthTokens>(AuthErrors.TokenReused);
            }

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

        // CO-004 (triage 8.2): revocación CONDICIONAL. `current.Revoke` solo persiste si nadie más
        // ha rotado este token desde que se leyó (token de concurrencia `RefreshToken.Version`).
        // Se persiste en un lote SOLO-UPDATE: dos carreras no pueden intercalar UPDATE+INSERT
        // (ciclo de locks de página en SQL Server ⇒ deadlock/víctima ⇒ 500); con revocación
        // aislada, el perdedor falla limpio en la escritura condicional.
        if (!await TrySaveChangesAsync(cancellationToken))
        {
            return Result.Failure<AuthTokens>(AuthErrors.TokenReused);
        }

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

    /// <summary>
    /// CO-004: guarda traduciendo la pérdida de concurrencia del almacén a <see langword="false"/>
    /// (el llamante devuelve <c>TokenReused</c>). Application no conoce EF; el almacén ya tradujo
    /// <c>DbUpdateConcurrencyException</c> a <see cref="RefreshTokenConcurrencyException"/>.
    /// </summary>
    private async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await refreshTokens.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (RefreshTokenConcurrencyException)
        {
            return false;
        }
    }
}
