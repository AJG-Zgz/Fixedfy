using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using FluentAssertions;
using MediatR;
using NSubstitute;

namespace Fixedfy.Application.Identity.Tests;

public class LogoutCommandHandlerTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly Guid _tenantId = Guid.NewGuid();

    private LogoutCommandHandler CreateHandler(InMemoryRefreshTokenStore store)
        => new(store, _clock, Substitute.For<IPublisher>());

    [Fact]
    public async Task Logout_RevokesToken()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        var secret = RefreshTokenSecret.Create();
        var token = TestUsers.CreateToken(user, secret, _tenantId, _clock);
        await store.AddAsync(token);

        var result = await CreateHandler(store).Handle(
            new LogoutCommand(secret, AllDevices: false, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        token.IsRevoked.Should().BeTrue();
    }

    [Fact]
    public async Task Logout_AllDevices_RevokesAll()
    {
        var user = TestUsers.CreateUser(_tenantId, clock: _clock);
        var store = new InMemoryRefreshTokenStore();
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));
        await store.AddAsync(TestUsers.CreateToken(user, RefreshTokenSecret.Create(), _tenantId, _clock));

        var result = await CreateHandler(store).Handle(
            new LogoutCommand(null, AllDevices: true, user.Id, _tenantId), default);

        result.IsSuccess.Should().BeTrue();
        store.Tokens.Should().OnlyContain(t => t.IsRevoked);
    }

    [Fact]
    public async Task Logout_UnknownToken_IsIdempotent()
    {
        var store = new InMemoryRefreshTokenStore();

        var result = await CreateHandler(store).Handle(
            new LogoutCommand("missing", AllDevices: false, null, null), default);

        result.IsSuccess.Should().BeTrue();
    }
}
