using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>US-5 (spec 004): desactivación con password + código; obligatoriedad por BD (H-11).</summary>
public class DisableTwoFactorTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSecretProtector _protector = new();
    private readonly FakeRecoveryCodeGenerator _codes = new();
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    private User CreateEnabledUser()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        TwoFactorTestSetup.EnableTwoFactor(user, _clock, hashes: _codes.Generate(10).Hashes);
        return user;
    }

    private DisableTwoFactorCommandHandler CreateHandler(
        User? user,
        MembershipSnapshot? membership,
        FakeTotpVerifier? totp = null)
    {
        totp ??= new FakeTotpVerifier { ValidSecret = "BASE32SECRET", ValidCode = "123456" };
        return new(
            new TwoFactorUserRepository(user is null ? [] : [user]),
            _rateLimiter,
            new FakePasswordHasher(),
            new FakeMembershipResolver(membership),
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            _protector,
            totp,
            _codes);
    }

    private static MembershipSnapshot AdminMembership(Guid tenantId) =>
        TestMemberships.Active(tenantId, role: "TenantAdmin");

    [Fact]
    public async Task Disable_AgentWithValidTotp_DisablesAndClearsState()
    {
        var user = CreateEnabledUser();
        var handler = CreateHandler(user, TestMemberships.Active(_tenantId, role: "Agent"));

        var result = await handler.Handle(
            new DisableTwoFactorCommand(user.Id.Value, "Secret123!", "123456", "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.UserId.Should().Be(user.Id.Value);
        result.Value.TenantId.Should().Be(_tenantId);
        user.TwoFactorEnabled.Should().BeFalse();
        user.TwoFactorSecret.Should().BeNull();
        user.RecoveryCodes.Should().BeEmpty();      // regla §6-2
        user.TwoFactorChallenges.Should().BeEmpty();
    }

    [Fact]
    public async Task Disable_ActiveTenantAdmin_Returns409TwoFactorMandatory()
    {
        var user = CreateEnabledUser();
        var handler = CreateHandler(user, AdminMembership(_tenantId));

        var result = await handler.Handle(
            new DisableTwoFactorCommand(user.Id.Value, "Secret123!", "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorMandatory.Code);
        user.TwoFactorEnabled.Should().BeTrue(); // la obligatoriedad manda (H-11/D8 solo gate)
    }

    [Fact]
    public async Task Disable_WrongPassword_Returns401WithoutDisabling()
    {
        var user = CreateEnabledUser();
        var handler = CreateHandler(user, TestMemberships.Active(_tenantId, role: "Agent"));

        var result = await handler.Handle(
            new DisableTwoFactorCommand(user.Id.Value, "WrongPass1!", "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        user.TwoFactorEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task Disable_InvalidCode_Returns400WithoutDisabling()
    {
        var user = CreateEnabledUser();
        var handler = CreateHandler(user, TestMemberships.Active(_tenantId, role: "Agent"));

        var result = await handler.Handle(
            new DisableTwoFactorCommand(user.Id.Value, "Secret123!", "999999"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorCodeInvalid.Code);
        user.TwoFactorEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task Disable_WithRecoveryCode_ConsumesCodeAndDisables()
    {
        var user = CreateEnabledUser();
        var validCode = _codes.Blocks.Single().PlaintextCodes[0];
        var handler = CreateHandler(user, TestMemberships.Active(_tenantId, role: "Agent"));

        var result = await handler.Handle(
            new DisableTwoFactorCommand(user.Id.Value, "Secret123!", validCode), default);

        result.IsSuccess.Should().BeTrue();
        user.TwoFactorEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Disable_WhenTwoFactorNotEnabled_Returns409TwoFactorNotEnabled()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var handler = CreateHandler(user, TestMemberships.Active(_tenantId, role: "Agent"));

        var result = await handler.Handle(
            new DisableTwoFactorCommand(user.Id.Value, "Secret123!"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorNotEnabled.Code);
    }

    [Fact]
    public async Task Disable_RateLimit_Returns429_UserPartitionOnly()
    {
        var user = CreateEnabledUser();
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(30));
        var handler = CreateHandler(user, TestMemberships.Active(_tenantId, role: "Agent"));

        var result = await handler.Handle(
            new DisableTwoFactorCommand(user.Id.Value, "Secret123!", "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        _rateLimiter.Keys.Should().ContainSingle().Which.Should()
            .Be(RateLimitKeys.TwoFactorDisableUser(user.Id.Value));
    }

    [Fact]
    public void Validator_MissingPassword_Fails()
    {
        var validator = new DisableTwoFactorCommandValidator();
        validator.Validate(new DisableTwoFactorCommand(Guid.NewGuid(), string.Empty)).IsValid.Should().BeFalse();
    }
}
