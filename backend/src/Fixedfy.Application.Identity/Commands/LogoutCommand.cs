using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using MediatR;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>
/// Logout individual (token actual) o global (<paramref name="AllDevices"/>).
/// El <paramref name="UserId"/> viene SIEMPRE del access token validado, no del cuerpo.
/// </summary>
public sealed record LogoutCommand(
    string? RefreshToken,
    bool AllDevices,
    Guid? UserId,
    Guid? TenantId,
    string? IpAddress = null) : ICommand<Result>;

public sealed class LogoutCommandHandler(
    IRefreshTokenStore refreshTokens,
    IDateTimeProvider clock,
    IPublisher publisher) : IRequestHandler<LogoutCommand, Result>
{
    public async Task<Result> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;

        if (request.AllDevices)
        {
            if (request.UserId is not { } userId || userId == Guid.Empty)
            {
                return Result.Success();
            }

            await refreshTokens.RevokeAllForUserAsync(UserId.From(userId), "LogoutAllDevices", cancellationToken);
            await refreshTokens.SaveChangesAsync(cancellationToken);

            await publisher.Publish(
                new UserLoggedOut(UserId.From(userId), request.TenantId ?? Guid.Empty, AllDevices: true, now),
                cancellationToken);

            return Result.Success();
        }

        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Result.Success();
        }

        var hash = RefreshTokenSecret.Hash(request.RefreshToken);
        var token = await refreshTokens.FindByHashAsync(hash, cancellationToken);

        if (token is null)
        {
            return Result.Success();
        }

        token.Revoke("UserLoggedOut", clock);
        await refreshTokens.SaveChangesAsync(cancellationToken);

        await publisher.Publish(
            new UserLoggedOut(token.UserId, token.TenantId, AllDevices: false, now),
            cancellationToken);

        return Result.Success();
    }
}
