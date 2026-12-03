using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Fixedfy.Application.Identity.Tests;

public class RefreshCommandHandlerTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly Guid _tenantId = Guid.NewGuid();

    private RefreshCommandHandler CreateHandler(InMemoryRefreshTokenStore store, User user)
        => new(
            store,
            new FakeJwtTokenGenerator(),
            new InMemoryUserRepository(user),
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

    [Fact]
    public async Task Refresh_Valid_RotatesToken()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var oldSecret = RefreshTokenSecret.Create();
        var oldToken = TestUsers.CreateToken(user, oldSecret, _tenantId, _clock);
        await store.AddAsync(oldToken);

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(oldSecret), default);

        result.IsSuccess.Should().BeTrue();
        oldToken.IsRevoked.Should().BeTrue();
        store.Tokens.Should().HaveCount(2);
        store.Tokens.Single(t => t.Id != oldToken.Id).PreviousTokenHash.Should().Be(oldToken.TokenHash);
        result.Value.RefreshToken.Should().NotBe(oldSecret);
    }

    [Fact]
    public async Task Refresh_Reused_RevokesChain()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var reusedSecret = RefreshTokenSecret.Create();
        var reused = TestUsers.CreateToken(user, reusedSecret, _tenantId, _clock);
        var active = TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock);
        reused.Revoke("Rotated", _clock);
        await store.AddAsync(reused);
        await store.AddAsync(active);

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(reusedSecret), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.TokenReused.Code);
        store.Tokens.Should().OnlyContain(t => t.IsRevoked);
    }

    [Fact]
    public async Task Refresh_Expired_Returns401()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var secret = RefreshTokenSecret.Create();
        var expired = TestUsers.CreateToken(user, secret, _tenantId, _clock, lifetime: TimeSpan.FromMinutes(-1));
        await store.AddAsync(expired);

        var result = await CreateHandler(store, user).Handle(new RefreshCommand(secret), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.RefreshExpired.Code);
    }

    [Fact]
    public async Task Refresh_MissingToken_Returns401()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);

        var result = await CreateHandler(new InMemoryRefreshTokenStore(), user).Handle(new RefreshCommand(""), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.MissingRefreshToken.Code);
    }

    [Fact]
    public async Task Refresh_UnknownToken_Returns401()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);

        var result = await CreateHandler(new InMemoryRefreshTokenStore(), user).Handle(new RefreshCommand("does-not-exist"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidRefreshToken.Code);
    }
}

