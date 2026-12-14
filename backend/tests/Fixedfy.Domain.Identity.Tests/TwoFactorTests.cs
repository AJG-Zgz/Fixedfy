using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Tests de 2FA en la raíz <see cref="User"/> (spec 004, T1): enrolamiento (US-1), confirmación,
/// desactivación (US-4/US-5) y el invariante <c>TwoFactorMandatory</c> (H-11: la REGLA vive en
/// Domain; el parámetro lo calcula Application con datos de BD, el flag de entorno no lo toca).
/// </summary>
public class TwoFactorTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly string[] DefaultCodeHashes = Enumerable.Range(1, 10).Select(i => $"hmac-{i:D2}").ToArray();

    private static User CreateUser() => User.Create(
        Email.Create("agent@example.com").Value,
        PasswordHash.CreateFromHash("hashed-password"),
        Clock).Value;

    private static User CreateUserWithTwoFactorEnabled()
    {
        var user = CreateUser();
        user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("opaque-cipher").Value, Clock).IsSuccess.Should().BeTrue();
        user.ConfirmTwoFactor(Clock).IsSuccess.Should().BeTrue();
        user.ReplaceRecoveryCodes(DefaultCodeHashes, Clock).IsSuccess.Should().BeTrue();
        return user;
    }

    // ------------------------------------------------------------------ Enrolamiento (US-1)

    [Fact]
    public void BeginTwoFactorEnrollment_WithoutPriorEnrollment_SetsPendingStateAndEmitsEvent()
    {
        var user = CreateUser();

        var result = user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("opaque-cipher").Value, Clock, tenantId: Guid.NewGuid());

        result.IsSuccess.Should().BeTrue();
        user.TwoFactorSecret.Should().NotBeNull();
        user.TwoFactorSecret!.Value.Should().Be("opaque-cipher");
        user.TwoFactorEnabled.Should().BeFalse(); // pendiente, NO habilitado (US-1)
        user.TwoFactorConfirmedAt.Should().BeNull();

        var @event = user.DomainEvents.OfType<TwoFactorEnrollmentStarted>().Should().ContainSingle().Subject;
        @event.UserId.Should().Be(user.Id);
        @event.TenantId.Should().NotBe(Guid.Empty);
        @event.OccurredAt.Should().Be(Clock.UtcNow);
    }

    [Fact]
    public void BeginTwoFactorEnrollment_WhenAlreadyEnabled_ReturnsTwoFactorAlreadyEnabled()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("another-cipher").Value, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorAlreadyEnabled"); // US-1: re-enrolar exige desactivar primero
        user.TwoFactorSecret!.Value.Should().Be("opaque-cipher"); // sin mutación
    }

    [Fact]
    public void BeginTwoFactorEnrollment_WithPendingEnrollment_OverwritesIt()
    {
        var user = CreateUser();

        user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("first-cipher").Value, Clock).IsSuccess.Should().BeTrue();

        var result = user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("second-cipher").Value, Clock);

        result.IsSuccess.Should().BeTrue(); // regla §6-1: sobrescribe el enrolamiento pendiente
        user.TwoFactorSecret!.Value.Should().Be("second-cipher");
        user.TwoFactorEnabled.Should().BeFalse();
        user.TwoFactorConfirmedAt.Should().BeNull();
        user.DomainEvents.OfType<TwoFactorEnrollmentStarted>().Should().HaveCount(2);
    }

    [Fact]
    public void BeginTwoFactorEnrollment_WithNullSecret_ReturnsEmptyTwoFactorSecret()
    {
        var user = CreateUser();

        var result = user.BeginTwoFactorEnrollment(null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyTwoFactorSecret");
        user.TwoFactorSecret.Should().BeNull();
    }

    // ------------------------------------------------------------------ Confirmación (US-1)

    [Fact]
    public void ConfirmTwoFactor_WithPendingEnrollment_EnablesTwoFactorAndEmitsEvent()
    {
        var user = CreateUser();
        user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("opaque-cipher").Value, Clock);
        user.ClearDomainEvents();

        var result = user.ConfirmTwoFactor(Clock, tenantId: Guid.NewGuid());

        result.IsSuccess.Should().BeTrue();
        user.TwoFactorEnabled.Should().BeTrue();
        user.TwoFactorConfirmedAt.Should().Be(Clock.UtcNow);
        user.TwoFactorSecret.Should().NotBeNull(); // el secreto permanece para la verificación TOTP

        var @event = user.DomainEvents.OfType<TwoFactorActivated>().Should().ContainSingle().Subject;
        @event.UserId.Should().Be(user.Id);
        @event.TenantId.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public void ConfirmTwoFactor_WithoutPendingEnrollment_ReturnsTwoFactorNotPending()
    {
        var user = CreateUser(); // nunca inició enrolamiento

        var result = user.ConfirmTwoFactor(Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorNotPending"); // US-1: 409 TwoFactorNotPending
        user.TwoFactorEnabled.Should().BeFalse();
    }

    [Fact]
    public void ConfirmTwoFactor_WhenAlreadyEnabled_ReturnsTwoFactorNotPending()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.ConfirmTwoFactor(Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorNotPending"); // ya no hay enrolamiento pendiente
    }

    // ------------------------------------------------------------------ Desactivación (US-4/US-5)

    [Fact]
    public void DisableTwoFactor_WithoutEnforcement_ClearsAllStateAndEmitsEvent()
    {
        var user = CreateUserWithTwoFactorEnabled();
        user.IssueTwoFactorChallenge("challenge-hash", TimeSpan.FromMinutes(5), Clock).IsSuccess.Should().BeTrue();
        user.ClearDomainEvents();

        var result = user.DisableTwoFactor(tenantAdminEnforcementActive: false, Clock, tenantId: Guid.NewGuid());

        result.IsSuccess.Should().BeTrue();
        user.TwoFactorEnabled.Should().BeFalse();
        user.TwoFactorSecret.Should().BeNull();      // secreto borrado (regla §6-2)
        user.TwoFactorConfirmedAt.Should().BeNull();
        user.RecoveryCodes.Should().BeEmpty();       // códigos borrados
        user.RemainingRecoveryCodes.Should().Be(0);
        user.TwoFactorChallenges.Should().BeEmpty(); // challenges pendientes invalidados

        var @event = user.DomainEvents.OfType<TwoFactorDisabled>().Should().ContainSingle().Subject;
        @event.UserId.Should().Be(user.Id);
        @event.TenantId.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public void DisableTwoFactor_WhenTenantAdminEnforcement_ReturnsTwoFactorMandatoryWithoutMutating()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.DisableTwoFactor(tenantAdminEnforcementActive: true, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorMandatory"); // US-4: 409 TwoFactorMandatory
        user.TwoFactorEnabled.Should().BeTrue();     // sin mutación parcial
        user.TwoFactorSecret.Should().NotBeNull();
        user.RecoveryCodes.Should().HaveCount(DefaultCodeHashes.Length);
        user.DomainEvents.OfType<TwoFactorDisabled>().Should().BeEmpty();
    }

    [Fact]
    public void DisableTwoFactor_WhenNotEnabled_ReturnsTwoFactorNotEnabled()
    {
        var user = CreateUser(); // nunca activó 2FA

        var result = user.DisableTwoFactor(tenantAdminEnforcementActive: false, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.TwoFactorNotEnabled");
    }

    /// <summary>H-11: la regla es independiente del flag de entorno — Application pasa
    /// <c>false</c> para un NO-admin (aunque el flag global esté activo) y el dominio permite.</summary>
    [Fact]
    public void DisableTwoFactor_WhenEnforcementActiveButNotAdminRole_DecidedByParameter_Succeeds()
    {
        var user = CreateUserWithTwoFactorEnabled();

        var result = user.DisableTwoFactor(tenantAdminEnforcementActive: false, Clock);

        result.IsSuccess.Should().BeTrue(); // Application decide con datos de BD (rol Agent, no admin)
    }
}
