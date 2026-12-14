using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>US-2/H-05 (spec 004): la rama 2FA del login emite challenge, jamás tokens ni LoginFailed.</summary>
public class LoginTwoFactorChallengeTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    private LoginCommandHandler CreateHandler(
        User? user,
        FakeChallengeTokenGenerator? generator = null,
        InMemoryRefreshTokenStore? store = null,
        MembershipSnapshot? membership = null)
    {
        generator ??= new FakeChallengeTokenGenerator();
        return new(
            new InMemoryUserRepository(user is null ? [] : [user]),
            new FakePasswordHasher(),
            store ?? new InMemoryRefreshTokenStore(),
            _rateLimiter,
            new FakeJwtTokenGenerator(),
            new FakeMembershipResolver(membership ?? TestMemberships.Active(_tenantId)),
            Substitute.For<IPublisher>(),
            _clock,
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            generator);
    }

    private User CreateEnabledUser()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        TwoFactorTestSetup.EnableTwoFactor(user, _clock);
        return user;
    }

    [Fact]
    public async Task Login_TwoFactorEnabled_ReturnsChallengeWithoutTokens()
    {
        var user = CreateEnabledUser();
        var store = new InMemoryRefreshTokenStore();
        var handler = CreateHandler(user, store: store);

        var result = await handler.Handle(
            new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TwoFactorRequired.Should().BeTrue();
        result.Value.TwoFactorToken.Should().NotBeNullOrEmpty();
        result.Value.ChallengeExpiresIn.Should().Be(300);
        result.Value.AccessToken.Should().BeEmpty(); // SIN sesión (US-2)
        result.Value.RefreshToken.Should().BeEmpty();
        store.Tokens.Should().BeEmpty(); // tampoco refresh emitido

        // El challenge se persiste SOLO como hash SHA-256 del token devuelto.
        user.ActiveTwoFactorChallenge.Should().NotBeNull();
        user.ActiveTwoFactorChallenge!.TokenHash.Should().Be(ChallengeTokenHasher.Hash(result.Value.TwoFactorToken!));
        user.ActiveTwoFactorChallenge.ExpiresAt.Should().Be(_clock.UtcNow.AddMinutes(5));
        user.LastLoginAt.Should().BeNull(); // el login REAL ocurre en verify
    }

    [Fact]
    public async Task Login_TwoFactorEnabled_PersistsChallengeInSingleSave()
    {
        var user = CreateEnabledUser();
        var store = new InMemoryRefreshTokenStore();
        var handler = CreateHandler(user, store: store);

        await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "agent"), default);

        // H3: un único commit del contexto compartido, sin INSERT de refresh (H3 del challenge).
        store.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Login_SecondLogin_ReplacesPreviousChallenge()
    {
        var user = CreateEnabledUser();
        var handler = CreateHandler(user);

        var first = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "agent"), default);
        var second = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "agent"), default);

        second.IsSuccess.Should().BeTrue();
        user.TwoFactorChallenges.Should().ContainSingle(); // regla §6-1: máximo UNO activo
        user.ActiveTwoFactorChallenge!.TokenHash.Should().Be(ChallengeTokenHasher.Hash(second.Value.TwoFactorToken!));
        user.ActiveTwoFactorChallenge.TokenHash.Should().NotBe(ChallengeTokenHasher.Hash(first.Value.TwoFactorToken!));
    }

    [Fact]
    public async Task Login_TwoFactorEnabled_WithWrongPassword_StillFailsWithLoginFailure()
    {
        var user = CreateEnabledUser();
        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "WrongPass1!", "10.0.0.1", "agent"), default);

        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        user.ActiveTwoFactorChallenge.Should().BeNull(); // sin challenge ante credenciales fallidas
    }

    [Fact]
    public async Task Login_NoTwoFactor_KeepsSessionShapeWithFlagFalse()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new LoginCommand("user@fixedfy.test", "Secret123!", "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TwoFactorRequired.Should().BeFalse();
        result.Value.TwoFactorToken.Should().BeNull();
        result.Value.AccessToken.Should().StartWith("access-token-");
        result.Value.RefreshToken.Should().NotBeNullOrEmpty();
    }
}
