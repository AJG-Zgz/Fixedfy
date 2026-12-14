using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Tests de los códigos de recuperación (spec 004, US-1/US-2/US-4): sustitución en bloque
/// (regla §6-4), unicidad/no vacío, ≥1 vigente (regla §6-2) y consumo de un solo uso (S-05:
/// la atomicidad de la carrera la da T2 con el concurrency token).
/// </summary>
public class RecoveryCodeTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly string[] FirstBlock = Enumerable.Range(1, 10).Select(i => $"hmac-first-{i:D2}").ToArray();
    private static readonly string[] SecondBlock = Enumerable.Range(1, 10).Select(i => $"hmac-second-{i:D2}").ToArray();

    private static User CreateUserWithTwoFactorEnabled()
    {
        var user = User.Create(
            Email.Create("agent@example.com").Value,
            PasswordHash.CreateFromHash("hashed-password"),
            Clock).Value;
        user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("opaque-cipher").Value, Clock).IsSuccess.Should().BeTrue();
        user.ConfirmTwoFactor(Clock).IsSuccess.Should().BeTrue();
        return user;
    }

    private static User CreateUserWithoutTwoFactor() => User.Create(
        Email.Create("agent@example.com").Value,
        PasswordHash.CreateFromHash("hashed-password"),
        Clock).Value;

    // ------------------------------------------------------------------ Sustitución en bloque

    [Fact]
    public void ReplaceRecoveryCodes_WhenEnabled_ReplacesWholeBlockAndEmitsEvent()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.ReplaceRecoveryCodes(FirstBlock, Clock).IsSuccess.Should().BeTrue();
        user.ClearDomainEvents();

        var result = user.ReplaceRecoveryCodes(SecondBlock, Clock, tenantId: Guid.NewGuid());

        result.IsSuccess.Should().BeTrue(); // regeneración US-4
        user.RecoveryCodes.Should().HaveCount(10);
        user.RecoveryCodes.Select(code => code.Hash).Should().BeEquivalentTo(SecondBlock); // el bloque anterior queda inválido
        user.RemainingRecoveryCodes.Should().Be(10);
        user.RecoveryCodes.Should().OnlyContain(code => !code.IsUsed);

        var @event = user.DomainEvents.OfType<RecoveryCodesRegenerated>().Should().ContainSingle().Subject;
        @event.UserId.Should().Be(user.Id);
        @event.TenantId.Should().NotBe(Guid.Empty);
        @event.CodeCount.Should().Be(10);
    }

    [Fact]
    public void ReplaceRecoveryCodes_WithEmptyHash_ReturnsEmptyRecoveryCodeHash()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.ReplaceRecoveryCodes(new[] { "hmac-1", "", "hmac-3" }, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyRecoveryCodeHash");
        user.RecoveryCodes.Should().BeEmpty(); // sin sustitución parcial
    }

    [Fact]
    public void ReplaceRecoveryCodes_WithWhitespaceHash_ReturnsEmptyRecoveryCodeHash()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.ReplaceRecoveryCodes(new[] { "   " }, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyRecoveryCodeHash");
    }

    [Fact]
    public void ReplaceRecoveryCodes_WithDuplicateHashes_ReturnsDuplicateRecoveryCodeHash()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.ReplaceRecoveryCodes(new[] { "hmac-1", "hmac-2", "hmac-1" }, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.DuplicateRecoveryCodeHash");
        user.RecoveryCodes.Should().BeEmpty();
    }

    /// <summary>Regla §6-2: al activar/regenerar debe quedar ≥1 código vigente (la cifra exacta, 10,
    /// no la impone el Domain).</summary>
    [Fact]
    public void ReplaceRecoveryCodes_WithEmptyCollection_ReturnsNoRecoveryCodes()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.ReplaceRecoveryCodes(Array.Empty<string>(), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.NoRecoveryCodes");
        user.RecoveryCodes.Should().BeEmpty();
    }

    [Fact]
    public void ReplaceRecoveryCodes_WithNullCollection_ReturnsNoRecoveryCodes()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.ReplaceRecoveryCodes(null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.NoRecoveryCodes");
    }

    [Fact]
    public void ReplaceRecoveryCodes_WhenTwoFactorNotEnabled_ReturnsTwoFactorNotEnabled()
    {
        var user = CreateUserWithoutTwoFactor();

        var result = user.ReplaceRecoveryCodes(FirstBlock, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorNotEnabled");
        user.RecoveryCodes.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ Consumo (S-05)

    [Fact]
    public void ConsumeRecoveryCode_ValidHash_MarksUsedAndEmitsEvent()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.ReplaceRecoveryCodes(FirstBlock, Clock);
        user.ClearDomainEvents();

        var result = user.ConsumeRecoveryCode(FirstBlock[3], Clock, tenantId: Guid.NewGuid());

        result.IsSuccess.Should().BeTrue();
        var used = user.RecoveryCodes.Single(code => code.Hash == FirstBlock[3]);
        used.IsUsed.Should().BeTrue();
        used.UsedAt.Should().Be(Clock.UtcNow);
        user.RemainingRecoveryCodes.Should().Be(9); // export US-6

        var @event = user.DomainEvents.OfType<RecoveryCodeUsed>().Should().ContainSingle().Subject;
        @event.UserId.Should().Be(user.Id);
        @event.TenantId.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public void ConsumeRecoveryCode_AlreadyUsedHash_ReturnsInvalidRecoveryCode()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.ReplaceRecoveryCodes(FirstBlock, Clock);
        user.ConsumeRecoveryCode(FirstBlock[0], Clock);

        var result = user.ConsumeRecoveryCode(FirstBlock[0], Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidRecoveryCode"); // reuso → US-2: TwoFactorCodeInvalid
        user.RemainingRecoveryCodes.Should().Be(9); // sin segundo consumo
    }

    [Fact]
    public void ConsumeRecoveryCode_UnknownHash_ReturnsInvalidRecoveryCode()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.ReplaceRecoveryCodes(FirstBlock, Clock);

        var result = user.ConsumeRecoveryCode("hmac-not-in-block", Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidRecoveryCode"); // mismo error que «ya usado»: sin oráculo
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ConsumeRecoveryCode_EmptyOrWhitespaceHash_ReturnsInvalidRecoveryCode(string hash)
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.ReplaceRecoveryCodes(FirstBlock, Clock);

        var result = user.ConsumeRecoveryCode(hash, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidRecoveryCode");
    }

    [Fact]
    public void ConsumeRecoveryCode_NullHash_ReturnsInvalidRecoveryCode()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.ReplaceRecoveryCodes(FirstBlock, Clock);

        var result = user.ConsumeRecoveryCode(null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidRecoveryCode");
    }

    [Fact]
    public void ConsumeRecoveryCode_WhenTwoFactorNotEnabled_ReturnsTwoFactorNotEnabled()
    {
        var user = CreateUserWithoutTwoFactor();

        var result = user.ConsumeRecoveryCode("hmac-1", Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorNotEnabled");
    }

    [Fact]
    public void ConsumeRecoveryCode_AfterDisableTwoFactor_ReturnsTwoFactorNotEnabled()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.ReplaceRecoveryCodes(FirstBlock, Clock);
        user.DisableTwoFactor(tenantAdminEnforcementActive: false, Clock);

        var result = user.ConsumeRecoveryCode(FirstBlock[0], Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorNotEnabled"); // el bloque ya no existe (limpiado)
    }
}
