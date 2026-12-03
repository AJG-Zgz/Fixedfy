using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Application.Messaging;
using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Fixedfy.Application.Identity.Commands;

/// <summary>Login con email/contraseña (spec 002, requirement «Login con credenciales»).</summary>
public sealed record LoginCommand(
    string Email,
    string Password,
    string? IpAddress = null,
    string? UserAgent = null) : ICommand<Result<AuthTokens>>;

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254);

        RuleFor(x => x.Password)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(512);
    }
}

public sealed class LoginCommandHandler(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IRefreshTokenStore refreshTokens,
    IRateLimiter rateLimiter,
    IJwtTokenGenerator jwtTokenGenerator,
    IMembershipResolver membershipResolver,
    IPublisher publisher,
    IDateTimeProvider clock,
    IOptions<AuthOptions> options) : IRequestHandler<LoginCommand, Result<AuthTokens>>
{
    private readonly AuthOptions _options = options.Value;

    public async Task<Result<AuthTokens>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var partitionKey = $"ratelimit:login:{request.IpAddress ?? "unknown"}:{normalizedEmail}";

        // Fail-closed: si el almacén de contadores falla, no se procesan credenciales.
        try
        {
            var decision = await rateLimiter.CheckAsync(
                partitionKey,
                _options.RateLimitLoginMax,
                TimeSpan.FromMinutes(_options.RateLimitWindowMinutes),
                cancellationToken);

            if (!decision.IsAllowed)
            {
                return Result.Failure<AuthTokens>(AuthErrors.RateLimitExceeded);
            }
        }
        catch (RateLimiterUnavailableException)
        {
            return Result.Failure<AuthTokens>(AuthErrors.RateLimiterUnavailable);
        }

        var user = await users.FindByEmailAsync(normalizedEmail, cancellationToken);
        if (user is null)
        {
            await publisher.Publish(
                new LoginFailed(normalizedEmail, request.IpAddress ?? "unknown", request.UserAgent ?? "unknown", "InvalidCredentials", now),
                cancellationToken);

            return Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials);
        }

        user.UnlockIfExpired(clock);

        if (!user.IsActive)
        {
            return Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials);
        }

        if (user.IsLockedOut(clock))
        {
            return Result.Failure<AuthTokens>(AuthErrors.AccountLocked);
        }

        if (!user.PasswordHash.Verify(request.Password, passwordHasher))
        {
            user.RecordLoginFailure(
                _options.LockoutMaxAttempts,
                TimeSpan.FromMinutes(_options.LockoutWindowMinutes),
                clock);

            await users.SaveChangesAsync(cancellationToken);
            await PublishDomainEventsAsync(user, cancellationToken);

            return user.IsLockedOut(clock)
                ? Result.Failure<AuthTokens>(AuthErrors.AccountLocked)
                : Result.Failure<AuthTokens>(AuthErrors.InvalidCredentials);
        }

        var login = user.RecordLoginSuccess(clock);
        if (login.IsFailure)
        {
            return Result.Failure<AuthTokens>(login.Error);
        }

        var tenantId = await membershipResolver.ResolveTenantIdAsync(user.Id, cancellationToken) ?? user.TenantId;
        if (tenantId is null || tenantId == Guid.Empty)
        {
            return Result.Failure<AuthTokens>(AuthErrors.NoActiveMembership);
        }

        var accessToken = jwtTokenGenerator.GenerateAccessToken(user.Id, tenantId.Value, now);
        var refreshSecret = RefreshTokenSecret.Create();
        var refreshToken = RefreshToken.Create(
            user.Id,
            tenantId.Value,
            RefreshTokenSecret.Hash(refreshSecret),
            previousTokenHash: null,
            expiresAt: now.AddDays(_options.RefreshTokenDays),
            clock,
            request.IpAddress,
            request.UserAgent);

        await refreshTokens.AddAsync(refreshToken, cancellationToken);
        await users.SaveChangesAsync(cancellationToken);
        await PublishDomainEventsAsync(user, cancellationToken);

        return Result.Success(new AuthTokens(
            user.Id,
            tenantId.Value,
            accessToken.Token,
            accessToken.ExpiresAt,
            refreshSecret,
            refreshToken.ExpiresAt));
    }

    private async Task PublishDomainEventsAsync(User user, CancellationToken cancellationToken)
    {
        foreach (var domainEvent in user.DomainEvents.ToArray())
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        user.ClearDomainEvents();
    }
}
