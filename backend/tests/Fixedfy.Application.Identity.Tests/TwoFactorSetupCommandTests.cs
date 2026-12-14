using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>US-1 paso 1 (spec 004): enrolamiento pendiente, secreto una vez, 409 y rate-limit 5/h.</summary>
public class TwoFactorSetupCommandTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSecretProtector _protector = new();
    private readonly FakeTotpSecretGenerator _generator = new();
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly RecordingAuditLogger _audit = new();

    private BeginTwoFactorSetupCommandHandler CreateHandler(User? user = null) => new(
        new InMemoryUserRepository(user is null ? [] : [user]),
        _rateLimiter,
        _clock,
        Substitute.For<IPublisher>(),
        Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
        _generator,
        _protector);

    [Fact]
    public async Task Setup_Success_PersistsPendingEncryptedSecretAndReturnsOnce()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new BeginTwoFactorSetupCommand(user.Id.Value, "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Secret.Should().Be(_generator.Next);
        result.Value.OtpauthUri.Should().Contain("otpauth://totp/");
        result.Value.OtpauthUri.Should().Contain("issuer=Fixedfy");
        result.Value.OtpauthUri.Should().Contain("algorithm=SHA1").And.Contain("digits=6").And.Contain("period=30");
        result.Value.OtpauthUri.Should().Contain(Uri.EscapeDataString("Fixedfy:user@fixedfy.test"));

        // Estado pendiente: secreto CIFRADO persistido, no habilitado.
        user.TwoFactorEnabled.Should().BeFalse();
        user.TwoFactorSecret.Should().NotBeNull();
        user.TwoFactorSecret!.Value.Should().NotBe(_generator.Next); // la cifra, nunca el claro
        user.TwoFactorSecret!.Value.Should().Be("ENC:" + _generator.Next);
    }

    [Fact]
    public async Task Setup_Twice_OverwritesPendingEnrollment_WithNewCipher()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var handler = CreateHandler(user);

        await handler.Handle(new BeginTwoFactorSetupCommand(user.Id.Value), default);
        _generator.Next = "JBSWY3DPEHPK3PXPNEWNEWNEWNEWNEWNEWN";
        var second = await handler.Handle(new BeginTwoFactorSetupCommand(user.Id.Value), default);

        second.IsSuccess.Should().BeTrue();
        user.TwoFactorSecret!.Value.Should().Be("ENC:JBSWY3DPEHPK3PXPNEWNEWNEWNEWNEWNEWN");
    }

    [Fact]
    public async Task Setup_WhenTwoFactorAlreadyEnabled_Returns409TwoFactorAlreadyEnabled()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        TwoFactorTestSetup.EnableTwoFactor(user, _clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new BeginTwoFactorSetupCommand(user.Id.Value), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.TwoFactorAlreadyEnabled.Code);
        _generator.Calls.Should().Be(0); // el secreto no se genera (no se filtra).
    }

    [Fact]
    public async Task Setup_UnknownActor_Returns401WithoutGeneratingSecret()
    {
        var handler = CreateHandler(user: null);

        var result = await handler.Handle(new BeginTwoFactorSetupCommand(Guid.NewGuid()), default);

        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        _generator.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Setup_RateLimit_Returns429()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(30));
        var handler = CreateHandler(user);

        var result = await handler.Handle(new BeginTwoFactorSetupCommand(user.Id.Value), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        _rateLimiter.Keys.Should().ContainSingle().Which.Should()
            .Be(RateLimitKeys.TwoFactorSetupUser(user.Id.Value)); // partición SOLO usuario
    }

    [Fact]
    public async Task Setup_RateLimiterUnavailable_FailsClosed()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        _rateLimiter.Failure = new RateLimiterUnavailableException();
        var handler = CreateHandler(user);

        var result = await handler.Handle(new BeginTwoFactorSetupCommand(user.Id.Value), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimiterUnavailable.Code);
    }

    [Fact]
    public void Validator_EmptyActorId_Fails()
    {
        var validator = new BeginTwoFactorSetupCommandValidator();
        validator.Validate(new BeginTwoFactorSetupCommand(Guid.Empty)).IsValid.Should().BeFalse();
    }
}
