using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Tests del challenge de login 2FA (spec 004, US-2): máximo 1 activo con reemplazo (§6-1),
/// exigencia de 2FA habilitado, lockout a los 5 fallos (S-05/D6) y consumo un solo propósito.
/// El hash/expiración los evalúa Application; Domain expone el estado.
/// </summary>
public class TwoFactorChallengeTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);
    private static readonly string[] DefaultCodeHashes = Enumerable.Range(1, 10).Select(i => $"hmac-{i:D2}").ToArray();

    private static User CreateUserWithTwoFactorEnabled()
    {
        var user = User.Create(
            Email.Create("agent@example.com").Value,
            PasswordHash.CreateFromHash("hashed-password"),
            Clock).Value;
        user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("opaque-cipher").Value, Clock).IsSuccess.Should().BeTrue();
        user.ConfirmTwoFactor(Clock).IsSuccess.Should().BeTrue();
        user.ReplaceRecoveryCodes(DefaultCodeHashes, Clock).IsSuccess.Should().BeTrue();
        return user;
    }

    private static User CreateUserWithoutTwoFactor() => User.Create(
        Email.Create("agent@example.com").Value,
        PasswordHash.CreateFromHash("hashed-password"),
        Clock).Value;

    // ------------------------------------------------------------------ Emisión

    [Fact]
    public void IssueTwoFactorChallenge_WhenEnabled_CreatesActiveChallengeWithTtl()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);

        result.IsSuccess.Should().BeTrue();
        var challenge = user.ActiveTwoFactorChallenge;
        challenge.Should().NotBeNull();
        challenge!.TokenHash.Should().Be("token-hash-1");
        challenge.UserId.Should().Be(user.Id);
        challenge.ExpiresAt.Should().Be(Clock.UtcNow.Add(FiveMinutes)); // ExpiresAt = now + ttl
        challenge.CreatedAt.Should().Be(Clock.UtcNow);
        challenge.FailedCount.Should().Be(0);
        challenge.IsLocked.Should().BeFalse();
    }

    [Fact]
    public void IssueTwoFactorChallenge_SecondIssue_ReplacesPreviousChallenge()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock).IsSuccess.Should().BeTrue();

        var result = user.IssueTwoFactorChallenge("token-hash-2", FiveMinutes, Clock);

        result.IsSuccess.Should().BeTrue(); // regla §6-1: un login nuevo invalida el challenge anterior
        user.TwoFactorChallenges.Should().ContainSingle(); // máximo 1 activo
        user.ActiveTwoFactorChallenge!.TokenHash.Should().Be("token-hash-2");
    }

    [Fact]
    public void IssueTwoFactorChallenge_WhenTwoFactorNotEnabled_ReturnsTwoFactorNotEnabled()
    {
        var user = CreateUserWithoutTwoFactor();

        var result = user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorNotEnabled");
        user.ActiveTwoFactorChallenge.Should().BeNull();
    }

    [Fact]
    public void IssueTwoFactorChallenge_WithNonPositiveTtl_ReturnsInvalidChallengeTtl()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.IssueTwoFactorChallenge("token-hash-1", TimeSpan.Zero, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidChallengeTtl");
        user.ActiveTwoFactorChallenge.Should().BeNull();
    }

    /// <summary>El hash vacío es violación de contrato de Application (patrón RefreshToken).</summary>
    [Fact]
    public void IssueTwoFactorChallenge_WithEmptyTokenHash_ThrowsArgumentException()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var act = () => user.IssueTwoFactorChallenge("  ", FiveMinutes, Clock);

        act.Should().Throw<ArgumentException>().WithParameterName("tokenHash");
    }

    // ------------------------------------------------------------------ Expiración (evaluada por Application, estado en Domain)

    [Fact]
    public void IssueTwoFactorChallenge_ExpiredChallenge_IsExposedAsExpired()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock).IsSuccess.Should().BeTrue();

        var beforeExpiry = new TestClock(Clock.UtcNow.Add(FiveMinutes).AddSeconds(-1));
        var atExpiry = new TestClock(Clock.UtcNow.Add(FiveMinutes));

        user.ActiveTwoFactorChallenge!.IsExpired(beforeExpiry).Should().BeFalse();
        user.ActiveTwoFactorChallenge.IsExpired(atExpiry).Should().BeTrue();
    }

    // ------------------------------------------------------------------ Fallos y lockout (US-2, S-05)

    [Fact]
    public void RecordTwoFactorChallengeFailure_FirstFailure_IncrementsCountAndEmitsEvent()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);
        user.ClearDomainEvents();

        var result = user.RecordTwoFactorChallengeFailure(Clock, tenantId: Guid.NewGuid());

        result.IsSuccess.Should().BeTrue();
        user.ActiveTwoFactorChallenge!.FailedCount.Should().Be(1);
        user.ActiveTwoFactorChallenge.IsLocked.Should().BeFalse();

        var @event = user.DomainEvents.OfType<TwoFactorChallengeFailed>().Should().ContainSingle().Subject;
        @event.UserId.Should().Be(user.Id);
        @event.FailedCount.Should().Be(1);
        @event.Locked.Should().BeFalse();
    }

    [Fact]
    public void RecordTwoFactorChallengeFailure_FifthFailure_LocksChallenge()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);

        for (var i = 1; i <= 5; i++)
        {
            var result = user.RecordTwoFactorChallengeFailure(Clock);
            result.IsSuccess.Should().BeTrue();
        }

        user.ActiveTwoFactorChallenge!.FailedCount.Should().Be(5);
        user.ActiveTwoFactorChallenge.IsLocked.Should().BeTrue(); // 5ª → inutilizable (US-2)

        var lastEvent = user.DomainEvents.OfType<TwoFactorChallengeFailed>().Last();
        lastEvent.FailedCount.Should().Be(5);
        lastEvent.Locked.Should().BeTrue(); // Application responde 403 TwoFactorLocked
    }

    [Fact]
    public void RecordTwoFactorChallengeFailure_AfterLocked_ReturnsTwoFactorLockedWithoutFurtherCounting()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);
        for (var i = 0; i < TwoFactorChallenge.MaxFailedAttempts; i++)
            user.RecordTwoFactorChallengeFailure(Clock);

        var result = user.RecordTwoFactorChallengeFailure(Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorLocked");
        user.ActiveTwoFactorChallenge!.FailedCount.Should().Be(TwoFactorChallenge.MaxFailedAttempts); // ya no cuenta
    }

    [Fact]
    public void RecordTwoFactorChallengeFailure_WithoutActiveChallenge_ReturnsTwoFactorChallengeNotFound()
    {
        var user = CreateUserWithTwoFactorEnabled(); // 2FA activo pero sin challenge emitido

        var result = user.RecordTwoFactorChallengeFailure(Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorChallengeNotFound");
    }

    // ------------------------------------------------------------------ Consumo (verify con código correcto)

    [Fact]
    public void ConsumeTwoFactorChallenge_WithActiveChallenge_RemovesIt()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);

        var result = user.ConsumeTwoFactorChallenge(Clock);

        result.IsSuccess.Should().BeTrue(); // un solo propósito: tras consume ya no hay challenge
        user.TwoFactorChallenges.Should().BeEmpty();
        user.ActiveTwoFactorChallenge.Should().BeNull();
    }

    [Fact]
    public void ConsumeTwoFactorChallenge_WhenLocked_ReturnsTwoFactorLocked()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);
        for (var i = 0; i < TwoFactorChallenge.MaxFailedAttempts; i++)
            user.RecordTwoFactorChallengeFailure(Clock);

        var result = user.ConsumeTwoFactorChallenge(Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorLocked"); // el challenge bloqueado NO se puede consumir
        user.ActiveTwoFactorChallenge!.IsLocked.Should().BeTrue(); // permanece
    }

    [Fact]
    public void ConsumeTwoFactorChallenge_WithoutActiveChallenge_ReturnsTwoFactorChallengeNotFound()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.ConsumeTwoFactorChallenge(Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorChallengeNotFound");
    }

    [Fact]
    public void ConsumeTwoFactorChallenge_AfterConsume_CannotConsumeAgain()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("token-hash-1", FiveMinutes, Clock);
        user.ConsumeTwoFactorChallenge(Clock);

        var result = user.ConsumeTwoFactorChallenge(Clock);

        result.IsFailure.Should().BeTrue(); // reutilización de token usado → Application responde 401 idéntico
    }
}
