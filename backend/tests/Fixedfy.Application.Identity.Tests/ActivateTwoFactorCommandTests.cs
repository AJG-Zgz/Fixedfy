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

/// <summary>US-1 paso 2 (spec 004): activación con TOTP + bloque de 10 códigos; 400/409/429.</summary>
public class ActivateTwoFactorCommandTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSecretProtector _protector = new();
    private readonly FakeRecoveryCodeGenerator _codes = new();
    private readonly FakeRateLimiter _rateLimiter = new();

    private User CreateUserWithPendingEnrollment()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        TwoFactorTestSetup.StartEnrollment(user, _clock);
        return user;
    }

    private ActivateTwoFactorCommandHandler CreateHandler(
        User? user,
        FakeTotpVerifier? totp = null)
    {
        totp ??= new FakeTotpVerifier { ValidSecret = "BASE32SECRET", ValidCode = "123456" };
        return new(
            new InMemoryUserRepository(user is null ? [] : [user]),
            _rateLimiter,
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            _protector,
            totp,
            _codes);
    }

    [Fact]
    public async Task Activate_WithValidTotp_ConfirmsAndIssuesTenRecoveryCodes()
    {
        var user = CreateUserWithPendingEnrollment();
        var handler = CreateHandler(user);

        var result = await handler.Handle(
            new ActivateTwoFactorCommand(user.Id.Value, "123456", "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Codes.Should().HaveCount(10);
        user.TwoFactorEnabled.Should().BeTrue();
        user.TwoFactorConfirmedAt.Should().Be(_clock.UtcNow);
        user.RecoveryCodes.Should().HaveCount(10);

        // Solo hashes persistidos; jamás los códigos en claro (H14/D6): el hash del fake es
        // derivado del claro, así que la equivalencia con el bloque demuestra que no hay claro.
        var expectedHashes = _codes.Blocks.Single().Hashes;
        user.RecoveryCodes.Select(code => code.Hash).Should().BeEquivalentTo(expectedHashes);
    }

    [Fact]
    public async Task Activate_InvalidTotp_Returns400WithoutConfirming()
    {
        var user = CreateUserWithPendingEnrollment();
        var handler = CreateHandler(user, new FakeTotpVerifier()); // nada válido

        var result = await handler.Handle(new ActivateTwoFactorCommand(user.Id.Value, "999999"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorCodeInvalid.Code);
        user.TwoFactorEnabled.Should().BeFalse();
        user.RecoveryCodes.Should().BeEmpty();
        _codes.Blocks.Should().BeEmpty();
    }

    [Fact]
    public async Task Activate_WithoutPendingEnrollment_Returns409TwoFactorNotPending()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock); // sin enrolamiento
        var handler = CreateHandler(user);

        var result = await handler.Handle(new ActivateTwoFactorCommand(user.Id.Value, "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorNotPending.Code);
    }

    [Fact]
    public async Task Activate_WhenAlreadyEnabled_Returns409TwoFactorNotPending()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        TwoFactorTestSetup.EnableTwoFactor(user, _clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new ActivateTwoFactorCommand(user.Id.Value, "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorNotPending.Code);
        _codes.Blocks.Should().BeEmpty(); // no se generan bloques nuevos
    }

    [Fact]
    public async Task Activate_UnknownActor_Returns401()
    {
        var handler = CreateHandler(user: null);

        var result = await handler.Handle(new ActivateTwoFactorCommand(Guid.NewGuid(), "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
    }

    [Fact]
    public async Task Activate_RateLimit_Returns429_UserPartitionFirst()
    {
        var user = CreateUserWithPendingEnrollment();
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(5));
        var handler = CreateHandler(user);

        var result = await handler.Handle(new ActivateTwoFactorCommand(user.Id.Value, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        // Con denegación en la primera partición el resto no se consulta (corte inmediato).
        _rateLimiter.Keys.Should().ContainSingle().Which.Should()
            .Be(RateLimitKeys.TwoFactorActivateUser(user.Id.Value));
    }

    /// <summary>La doble partición (usuario+IP) se consulta EN ORDEN cuando la primera permite.</summary>
    [Fact]
    public async Task Activate_BothPartitionsConsultedInOrder_WhenFirstAllows()
    {
        var user = CreateUserWithPendingEnrollment();
        var scripted = new ScriptedRateLimiter(RateLimitDecision.Allow(9), RateLimitDecision.Deny(TimeSpan.FromMinutes(3)));
        var handler = new ActivateTwoFactorCommandHandler(
            new InMemoryUserRepository([user]),
            scripted,
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            _protector,
            new FakeTotpVerifier { ValidSecret = "BASE32SECRET", ValidCode = "123456" },
            _codes);

        var result = await handler.Handle(new ActivateTwoFactorCommand(user.Id.Value, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        scripted.Keys.Should().BeEquivalentTo(
            RateLimitKeys.TwoFactorActivateUser(user.Id.Value),
            RateLimitKeys.TwoFactorActivateIp("10.0.0.1"));
    }

    /// <summary>Rate limiter con decisiones programadas en cola (para probar el orden de particiones).</summary>
    private sealed class ScriptedRateLimiter(params RateLimitDecision[] decisions) : IRateLimiter
    {
        private int _index;

        public List<string> Keys { get; } = [];

        public Task<RateLimitDecision> CheckAsync(
            string partitionKey,
            int maxRequests,
            TimeSpan window,
            CancellationToken cancellationToken = default)
        {
            Keys.Add(partitionKey);
            var decision = _index < decisions.Length ? decisions[_index] : RateLimitDecision.Allow(9);
            _index++;
            return Task.FromResult(decision);
        }
    }

    [Fact]
    public async Task Activate_RateLimiterUnavailable_FailsClosed()
    {
        var user = CreateUserWithPendingEnrollment();
        _rateLimiter.Failure = new RateLimiterUnavailableException();
        var handler = CreateHandler(user);

        var result = await handler.Handle(new ActivateTwoFactorCommand(user.Id.Value, "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimiterUnavailable.Code);
    }

    [Fact]
    public void Validator_ShortOrEmptyCode_Fails()
    {
        var validator = new ActivateTwoFactorCommandValidator();
        validator.Validate(new ActivateTwoFactorCommand(Guid.NewGuid(), string.Empty)).IsValid.Should().BeFalse();
        validator.Validate(new ActivateTwoFactorCommand(Guid.NewGuid(), "12345")).IsValid.Should().BeFalse();
    }
}
