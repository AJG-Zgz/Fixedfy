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

/// <summary>US-4 (spec 004): regeneración del bloque de códigos; TOTP o recovery code; 409/400/429.</summary>
public class RegenerateRecoveryCodesTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSecretProtector _protector = new();
    private readonly FakeRecoveryCodeGenerator _codes = new();
    private readonly FakeRateLimiter _rateLimiter = new();

    private User CreateEnabledUser(FakeRecoveryCodeGenerator? generator = null)
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var seed = generator ?? _codes;
        TwoFactorTestSetup.EnableTwoFactor(user, _clock, hashes: seed.Generate(10).Hashes);
        return user;
    }

    private RegenerateRecoveryCodesCommandHandler CreateHandler(
        User? user,
        FakeTotpVerifier? totp = null,
        TwoFactorUserRepository? repository = null)
    {
        totp ??= new FakeTotpVerifier { ValidSecret = "BASE32SECRET", ValidCode = "123456" };
        return new(
            repository ?? new TwoFactorUserRepository(user is null ? [] : [user]),
            _rateLimiter,
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            _protector,
            totp,
            _codes);
    }

    [Fact]
    public async Task Regenerate_WithValidTotp_ReplacesBlockAndReturnsTenNewCodes()
    {
        var user = CreateEnabledUser();
        var oldHashes = user.RecoveryCodes.Select(code => code.Hash).ToArray();
        var handler = CreateHandler(user);

        var result = await handler.Handle(
            new RegenerateRecoveryCodesCommand(user.Id.Value, "123456", "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Codes.Should().HaveCount(10).And.NotIntersectWith(
            oldHashes.Select(hash => hash.Replace("MAC:", string.Empty)).ToList());

        // El bloque anterior queda inválido (regla §6-4).
        var newHashes = _codes.Blocks[^1].Hashes;
        user.RecoveryCodes.Select(code => code.Hash).Should().BeEquivalentTo(newHashes);
        user.RecoveryCodes.Select(code => code.Hash).Should().NotContain(oldHashes);
    }

    [Fact]
    public async Task Regenerate_WithRecoveryCode_ConsumesItAndReplacesBlock()
    {
        var user = CreateEnabledUser();
        var validCode = _codes.Blocks.Single().PlaintextCodes[0];
        var handler = CreateHandler(user);

        var result = await handler.Handle(
            new RegenerateRecoveryCodesCommand(user.Id.Value, validCode), default);

        result.IsSuccess.Should().BeTrue();
        user.RecoveryCodes.Should().HaveCount(10);

        // El bloque nuevo sustituye al anterior (regla §6-4): los hashes son los del bloque
        // generado en esta operación y el consumido ya no figura (el bloque se reemplazó).
        var newHashes = _codes.Blocks[^1].Hashes;
        user.RecoveryCodes.Select(code => code.Hash).Should().BeEquivalentTo(newHashes);
    }

    [Fact]
    public async Task Regenerate_InvalidCode_Returns400TwoFactorCodeInvalid()
    {
        var user = CreateEnabledUser();
        var handler = CreateHandler(user, new FakeTotpVerifier()); // TOTP no válido

        var result = await handler.Handle(new RegenerateRecoveryCodesCommand(user.Id.Value, "WRONG!"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorCodeInvalid.Code);
        _codes.Blocks.Should().ContainSingle(); // solo el bloque semilla, ninguno nuevo
    }

    [Fact]
    public async Task Regenerate_WhenTwoFactorNotEnabled_Returns409TwoFactorNotEnabled()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var handler = CreateHandler(user);

        var result = await handler.Handle(new RegenerateRecoveryCodesCommand(user.Id.Value, "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorNotEnabled.Code);
    }

    [Fact]
    public async Task Regenerate_RateLimit_Returns429_UserPartitionOnly()
    {
        var user = CreateEnabledUser();
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(45));
        var handler = CreateHandler(user);

        var result = await handler.Handle(new RegenerateRecoveryCodesCommand(user.Id.Value, "123456"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        _rateLimiter.Keys.Should().ContainSingle().Which.Should()
            .Be(RateLimitKeys.TwoFactorRegenerateUser(user.Id.Value));
    }

    /// <summary>S-05: el consumo del recovery code pierde la carrera ⇒ 400 uniforme y NADA persistido.</summary>
    [Fact]
    public async Task Regenerate_ConcurrencyLostOnRecoveryConsumption_Returns400AndPersistsNothing()
    {
        var user = CreateEnabledUser();
        var validCode = _codes.Blocks.Single().PlaintextCodes[0];
        var repository = new TwoFactorUserRepository(user) { SaveChangesFailure = new UserConcurrencyException() };
        var handler = CreateHandler(user, repository: repository);

        var result = await handler.Handle(new RegenerateRecoveryCodesCommand(user.Id.Value, validCode), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorCodeInvalid.Code);
        repository.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public void Validator_InvalidCode_Fails()
    {
        var validator = new RegenerateRecoveryCodesCommandValidator();
        validator.Validate(new RegenerateRecoveryCodesCommand(Guid.NewGuid(), "12")).IsValid.Should().BeFalse();
    }
}
