using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Fixedfy.Application.Identity.Tests;

public class LoginCommandHandlerTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakePasswordHasher _hasher = new();
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly RecordingAuditLogger _audit = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    private LoginCommandHandler CreateHandler(User? user = null)
        => new(
            new InMemoryUserRepository(user is null ? [] : [user]),
            _hasher,
            new InMemoryRefreshTokenStore(),
            _rateLimiter,
            new FakeJwtTokenGenerator(),
            new FakeMembershipResolver(_tenantId),
            Substitute.For<IPublisher>(),
            _clock,
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

    [Fact]
    public async Task Login_Success_ReturnsTokens()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AccessToken.Should().StartWith("access-token-");
        result.Value.RefreshToken.Should().NotBeNullOrEmpty();
        result.Value.TenantId.Should().Be(_tenantId);
        user.LastLoginAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public async Task Login_WrongPassword_Returns401()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "WrongPass123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        user.AccessFailedCount.Should().Be(1);
    }

    [Fact]
    public async Task Login_Locked_Returns403()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        for (var i = 0; i < 5; i++)
        {
            user.RecordLoginFailure(5, TimeSpan.FromMinutes(15), _clock);
        }

        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.AccountLocked.Code);
    }

    [Fact]
    public async Task Login_RateLimit_Returns429()
    {
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(5));
        var handler = CreateHandler(TestUsers.CreateUser(_tenantId, clock: _clock));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
    }

    [Fact]
    public async Task Login_RateLimiterUnavailable_FailsClosed()
    {
        _rateLimiter.Failure = new RateLimiterUnavailableException();
        var handler = CreateHandler(TestUsers.CreateUser(_tenantId, clock: _clock));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.RateLimiterUnavailable.Code);
    }

    [Fact]
    public async Task Login_NoMembership_Returns403()
    {
        var user = TestUsers.CreateUser(tenantId: null, clock: _clock);
        var handler = new LoginCommandHandler(
            new InMemoryUserRepository(user),
            _hasher,
            new InMemoryRefreshTokenStore(),
            _rateLimiter,
            new FakeJwtTokenGenerator(),
            new FakeMembershipResolver(null),
            Substitute.For<IPublisher>(),
            _clock,
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "test-agent"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.NoActiveMembership.Code);
    }
}

