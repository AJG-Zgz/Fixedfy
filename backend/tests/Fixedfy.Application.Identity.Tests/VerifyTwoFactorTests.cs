using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>
/// US-2 (spec 004): verify del challenge. Éxito/códigos, 401 uniforme (expirado/usado/ajeno/S-11),
/// 5 fallos → lock, H-06 concurrencia del FailedCount, S-05 doble consumo, particiones S-08.
/// </summary>
public class VerifyTwoFactorTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSecretProtector _protector = new();
    private readonly FakeRecoveryCodeGenerator _codes = new();
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly FakeJwtTokenGenerator _jwt = new();
    private readonly RecordingAuditLogger _audit = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    private const string ChallengeToken = "challenge-opaque-token-0123456789abcdef";

    private User CreateEnabledUserWithChallenge(
        TwoFactorUserRepository? repository = null)
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        TwoFactorTestSetup.EnableTwoFactor(user, _clock, hashes: _codes.Generate(10).Hashes);
        TwoFactorTestSetup.IssueChallenge(user, ChallengeToken, _clock);
        if (repository is null)
        {
            repository = new TwoFactorUserRepository(user);
        }
        else
        {
            repository.Add(user); // el test debe ver el MISMO agregado al re-leer
        }

        return user;
    }

    private VerifyTwoFactorCommandHandler CreateHandler(
        User? user,
        TwoFactorUserRepository? repository = null,
        FakeTotpVerifier? totp = null,
        MembershipSnapshot? membership = null,
        bool withoutMembership = false,
        InMemoryRefreshTokenStore? refreshTokens = null)
    {
        totp ??= new FakeTotpVerifier { ValidSecret = "BASE32SECRET", ValidCode = "123456" };
        repository ??= new TwoFactorUserRepository(user is null ? [] : [user]);
        return new(
            repository,
            refreshTokens ?? new InMemoryRefreshTokenStore(),
            _jwt,
            new FakeMembershipResolver(withoutMembership ? null : (membership ?? TestMemberships.Active(_tenantId))),
            _rateLimiter,
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            _protector,
            totp,
            _codes);
    }

    [Fact]
    public async Task Verify_WithValidTotp_EmitsSessionAndConsumesChallenge()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AccessToken.Should().StartWith("access-token-");
        result.Value.RefreshToken.Should().NotBeNullOrEmpty();
        result.Value.TenantId.Should().Be(_tenantId);
        result.Value.TwoFactorRequired.Should().BeFalse();
        user.ActiveTwoFactorChallenge.Should().BeNull(); // consumido (regla §3)
        user.LastLoginAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public async Task Verify_WithRecoveryCode_EmitsSessionAndConsumesCode()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        var validCode = _codes.Blocks.Single().PlaintextCodes[0];
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, validCode, "10.0.0.1", "agent"), default);

        result.IsSuccess.Should().BeTrue();
        user.RecoveryCodes.Should().ContainSingle(code => code.IsUsed);
    }

    [Fact]
    public async Task Verify_UnknownToken_Returns401Uniform()
    {
        var user = CreateEnabledUserWithChallenge();
        var handler = CreateHandler(user);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand("totally-unknown-token", "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorTokenInvalid.Code);
    }

    [Fact]
    public async Task Verify_ExpiredChallenge_Returns401Uniform()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        _clock.Advance(TimeSpan.FromMinutes(6)); // TTL 5 min
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorTokenInvalid.Code);
        user.ActiveTwoFactorChallenge.Should().NotBeNull(); // no se consume
    }

    /// <summary>Token «usado/ajeno»: un login posterior reemplaza el challenge (regla §6-1) y el hash antiguo ya no existe.</summary>
    [Fact]
    public async Task Verify_ChallengeReplacedByNewerLogin_OldTokenReturns401()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        TwoFactorTestSetup.IssueChallenge(user, "newer-token-replaced-old", _clock);
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorTokenInvalid.Code);
    }

    /// <summary>S-11: 2FA desactivada (o enrolamiento sobrescrito) entre login y verify ⇒ 401 idéntico.
    /// El dominio limpia los challenges al desactivar (regla §6-2), de modo que el lookup por hash
    /// no encuentra usuario: 401 uniforme. El caso de fila RESIDUAL en BD (challenge sin 2FA) es
    /// de integración dual-BD (BE-05): esta suite cubre la rama del guard con el challenge ya consumido.</summary>
    [Fact]
    public async Task Verify_TwoFactorDisabledBetweenLoginAndVerify_Returns401()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        Assert.True(user.DisableTwoFactor(false, _clock).IsSuccess); // limpia challenges (regla §6-2)
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorTokenInvalid.Code);
        user.ActiveTwoFactorChallenge.Should().BeNull();
    }

    [Fact]
    public async Task Verify_FiveInvalidCodes_LocksChallenge_FourTimes400Then403()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        var handler = CreateHandler(user, repository);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var result = await handler.Handle(
                new VerifyTwoFactorCommand(ChallengeToken, "999999", "10.0.0.1"), default);
            result.Error.Code.Should().Be(AuthErrors.TwoFactorCodeInvalid.Code, $"intento {attempt}");
        }

        var fifth = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "999999", "10.0.0.1"), default);

        fifth.Error.Code.Should().Be(AuthErrors.TwoFactorLocked.Code);
        user.ActiveTwoFactorChallenge!.IsLocked.Should().BeTrue();

        // El 6.º intento (challenge ya bloqueado) sigue devolviendo 403 TwoFactorLocked.
        var sixth = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);
        sixth.Error.Code.Should().Be(AuthErrors.TwoFactorLocked.Code);
    }

    /// <summary>H-06: la carrera pierde el UPDATE del FailedCount ⇒ relectura + 1 reintento; el fallo NUNCA se pierde.</summary>
    [Fact]
    public async Task Verify_ConcurrencyLossOnFailure_RetriesAndNeverLosesFailure()
    {
        var repository = new TwoFactorUserRepository()
        {
            SaveChangesFailure = new UserConcurrencyException(),
            SaveChangesFailureOnce = true,
        };
        var user = CreateEnabledUserWithChallenge(repository);
        // Tres fallos previos del challenge (contador en 3): el fallo en curso debe llegar a 5.
        user.RecordTwoFactorChallengeFailure(_clock);
        user.RecordTwoFactorChallengeFailure(_clock);
        user.RecordTwoFactorChallengeFailure(_clock);
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "999999", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorLocked.Code);
        user.ActiveTwoFactorChallenge!.FailedCount.Should().Be(5); // 3 previos + 2 (reintento incluido)
        repository.SaveChangesCalls.Should().Be(2);
    }

    /// <summary>S-05: el verify GANADOR de la carrera consume; el perdedor responde 401 y NO emite segunda sesión.</summary>
    [Fact]
    public async Task Verify_ConcurrencyLossOnSuccess_LoserGets401AndNeverSecondSession()
    {
        var repository = new TwoFactorUserRepository { SaveChangesFailure = new UserConcurrencyException() };
        var user = CreateEnabledUserWithChallenge(repository);
        var store = new InMemoryRefreshTokenStore();
        var handler = CreateHandler(user, repository, refreshTokens: store);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.TwoFactorTokenInvalid.Code);
        repository.SaveChangesCalls.Should().Be(1); // un solo intento de commit; nunca confirma sesión
    }

    [Fact]
    public async Task Verify_ValidChallenge_ConsumesUserAndIpPartitions()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        var handler = CreateHandler(user, repository);

        await handler.Handle(new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        // S-08: techo por IP SIEMPRE; challenge válido ⇒ particiones usuario+IP.
        _rateLimiter.Keys.Should().BeEquivalentTo(
            RateLimitKeys.TwoFactorVerifyIpCeiling("10.0.0.1"),
            RateLimitKeys.TwoFactorVerifyUser(user.Id.Value),
            RateLimitKeys.TwoFactorVerifyIp("10.0.0.1"));
    }

    [Fact]
    public async Task Verify_InvalidChallenge_UsesTokenPartitionAndNeverUserPartition()
    {
        var user = CreateEnabledUserWithChallenge();
        var handler = CreateHandler(user);

        await handler.Handle(new VerifyTwoFactorCommand("unknown-token", "123456", "10.0.0.1"), default);

        var tokenHash = ChallengeTokenHasher.Hash("unknown-token");
        _rateLimiter.Keys.Should().BeEquivalentTo(
            RateLimitKeys.TwoFactorVerifyIpCeiling("10.0.0.1"),
            RateLimitKeys.TwoFactorVerifyInvalidToken("10.0.0.1", tokenHash));
        _rateLimiter.Keys.Should().NotContain(RateLimitKeys.TwoFactorVerifyUser(user.Id.Value));
    }

    [Fact]
    public async Task Verify_IpCeilingExceeded_Returns429_EvenWithValidChallenge()
    {
        var user = CreateEnabledUserWithChallenge();
        var handler = CreateHandler(user);
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromSeconds(30));

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        _rateLimiter.Keys.Should().ContainSingle().Which.Should()
            .Be(RateLimitKeys.TwoFactorVerifyIpCeiling("10.0.0.1")); // denegado ANTES del resto
    }

    [Fact]
    public async Task Verify_RateLimiterUnavailable_FailsClosed()
    {
        var user = CreateEnabledUserWithChallenge();
        _rateLimiter.Failure = new RateLimiterUnavailableException();
        var handler = CreateHandler(user);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimiterUnavailable.Code);
    }

    [Fact]
    public async Task Verify_SuccessWithoutMembership_Returns403NoActiveMembership()
    {
        var repository = new TwoFactorUserRepository();
        var user = CreateEnabledUserWithChallenge(repository);
        var handler = CreateHandler(user, repository, withoutMembership: true);

        var result = await handler.Handle(
            new VerifyTwoFactorCommand(ChallengeToken, "123456", "10.0.0.1"), default);

        result.Error.Code.Should().Be(AuthErrors.NoActiveMembership.Code);
    }

    [Fact]
    public void Validator_InvalidPayloads_Fail()
    {
        var validator = new VerifyTwoFactorCommandValidator();
        validator.Validate(new VerifyTwoFactorCommand(string.Empty, "123456")).IsValid.Should().BeFalse();
        validator.Validate(new VerifyTwoFactorCommand("token", string.Empty)).IsValid.Should().BeFalse();
    }
}
