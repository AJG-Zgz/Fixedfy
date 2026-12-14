using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Tests de la anonimización RGPD (spec 004, US-7 D3, US-8 retención): placeholder válido y
/// distinto, hash señuelo, limpieza de 2FA, evento <c>AccountDeleted</c>, idempotencia-inversa
/// y aceptación del placeholder canónico <c>deleted-{guid}@anonymized.invalid</c> por la regex
/// del VO <c>Email</c> (ARCH-01: verificado en su día, aquí se fija con test).
/// </summary>
public class UserAnonymizeTests
{
    private static readonly TestClock Clock = TestClock.Default;
    private static readonly string[] DefaultCodeHashes = Enumerable.Range(1, 10).Select(i => $"hmac-{i:D2}").ToArray();

    private static User CreateUserWithFullTwoFactorState()
    {
        var user = User.Create(
            Email.Create("agent@example.com").Value,
            PasswordHash.CreateFromHash("argon2-real-hash"),
            Clock).Value;
        user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("opaque-cipher").Value, Clock).IsSuccess.Should().BeTrue();
        user.ConfirmTwoFactor(Clock).IsSuccess.Should().BeTrue();
        user.ReplaceRecoveryCodes(DefaultCodeHashes, Clock).IsSuccess.Should().BeTrue();
        user.IssueTwoFactorChallenge("challenge-hash", TimeSpan.FromMinutes(5), Clock).IsSuccess.Should().BeTrue();
        return user;
    }

    // ------------------------------------------------------------------ Éxito

    [Fact]
    public void Anonymize_ValidPlaceholder_AnonymizesInPlaceAndEmitsAccountDeleted()
    {
        var user = CreateUserWithFullTwoFactorState();
        var decoy = PasswordHash.CreateFromHash("dummy-decoy-hash");
        user.ClearDomainEvents();

        var result = user.Anonymize("deleted-abc@anonymized.invalid", decoy, Clock, tenantId: Guid.NewGuid());

        result.IsSuccess.Should().BeTrue();
        user.Email.Value.Should().Be("deleted-abc@anonymized.invalid"); // email → placeholder
        user.PasswordHash.Value.Should().Be("dummy-decoy-hash");        // hash inservible (señuelo)
        user.IsActive.Should().BeFalse();
        user.IsAnonymized.Should().BeTrue();
        // Limpieza completa del 2FA (US-7: secreto TOTP y códigos eliminados)
        user.TwoFactorSecret.Should().BeNull();
        user.TwoFactorEnabled.Should().BeFalse();
        user.TwoFactorConfirmedAt.Should().BeNull();
        user.RecoveryCodes.Should().BeEmpty();
        user.TwoFactorChallenges.Should().BeEmpty();

        var @event = user.DomainEvents.OfType<AccountDeleted>().Should().ContainSingle().Subject;
        @event.UserId.Should().Be(user.Id);
        @event.TenantId.Should().NotBe(Guid.Empty);
        @event.OccurredAt.Should().Be(Clock.UtcNow);
    }

    /// <summary>US-8 (H-07): el job de retención anonimiza usuarios YA inactivos.</summary>
    [Fact]
    public void Anonymize_InactiveUser_StillAnonymizes()
    {
        var user = CreateUserWithFullTwoFactorState();
        user.Deactivate(); // desactivado por el admin, pero aún con PII

        var result = user.Anonymize("deleted-abc@anonymized.invalid", PasswordHash.CreateFromHash("decoy"), Clock);

        result.IsSuccess.Should().BeTrue();
        user.IsAnonymized.Should().BeTrue();
        user.Email.Value.Should().Be("deleted-abc@anonymized.invalid");
    }

    /// <summary>ARCH-01: el placeholder canónico <c>deleted-{userId:N}@anonymized.invalid</c> debe
    /// pasar la regex del VO Email (test lo fija; el flujo real usa ese formato).</summary>
    [Fact]
    public void Anonymize_CanonicalDeletedPlaceholder_IsAcceptedByEmailVo()
    {
        var canonicalPlaceholder = $"deleted-{Guid.NewGuid():N}@anonymized.invalid";

        var voResult = Email.Create(canonicalPlaceholder);
        voResult.IsSuccess.Should().BeTrue();

        var user = CreateUserWithFullTwoFactorState();
        var result = user.Anonymize(canonicalPlaceholder, PasswordHash.CreateFromHash("decoy"), Clock);

        result.IsSuccess.Should().BeTrue();
        user.Email.Value.Should().Be(canonicalPlaceholder.ToLowerInvariant()); // el VO normaliza a minúsculas
    }

    // ------------------------------------------------------------------ Validación del placeholder

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Anonymize_EmptyPlaceholder_ReturnsEmptyPlaceholder(string placeholder)
    {
        var user = CreateUserWithFullTwoFactorState();

        var result = user.Anonymize(placeholder, PasswordHash.CreateFromHash("decoy"), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyPlaceholder");
        user.Email.Value.Should().Be("agent@example.com"); // sin mutación
    }

    [Fact]
    public void Anonymize_NullPlaceholder_ReturnsEmptyPlaceholder()
    {
        var user = CreateUserWithFullTwoFactorState();

        var result = user.Anonymize(null, PasswordHash.CreateFromHash("decoy"), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyPlaceholder");
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("sin-arroba.example.com")]
    public void Anonymize_InvalidPlaceholderEmail_ReturnsInvalidPlaceholderEmail(string placeholder)
    {
        var user = CreateUserWithFullTwoFactorState();

        var result = user.Anonymize(placeholder, PasswordHash.CreateFromHash("decoy"), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.InvalidPlaceholderEmail");
        user.Email.Value.Should().Be("agent@example.com"); // sin mutación
    }

    [Fact]
    public void Anonymize_PlaceholderSameAsCurrentEmail_ReturnsPlaceholderSameAsCurrentEmail()
    {
        var user = CreateUserWithFullTwoFactorState();

        var result = user.Anonymize("agent@example.com", PasswordHash.CreateFromHash("decoy"), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.PlaceholderSameAsCurrentEmail"); // exige placeholder distinto
        user.Email.Value.Should().Be("agent@example.com");
        user.IsAnonymized.Should().BeFalse();
    }

    [Fact]
    public void Anonymize_EmptyDecoyHash_ReturnsEmptyPasswordHash()
    {
        var user = CreateUserWithFullTwoFactorState();

        var result = user.Anonymize("deleted-abc@anonymized.invalid", PasswordHash.CreateFromHash(""), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyPasswordHash");
        user.PasswordHash.Value.Should().Be("argon2-real-hash"); // sin dejar la cuenta sin credencial
    }

    [Fact]
    public void Anonymize_NullDecoyHash_ReturnsEmptyPasswordHash()
    {
        var user = CreateUserWithFullTwoFactorState();

        var result = user.Anonymize("deleted-abc@anonymized.invalid", null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("User.EmptyPasswordHash");
    }

    // ------------------------------------------------------------------ Idempotencia-inversa (US-8)

    [Fact]
    public void Anonymize_SecondCall_ReturnsAlreadyAnonymizedWithoutMutating()
    {
        var user = CreateUserWithFullTwoFactorState();
        user.Anonymize("deleted-abc@anonymized.invalid", PasswordHash.CreateFromHash("decoy"), Clock).IsSuccess.Should().BeTrue();

        var result = user.Anonymize("deleted-other@anonymized.invalid", PasswordHash.CreateFromHash("another-decoy"), Clock);

        result.IsFailure.Should().BeTrue(); // irreversible: segunda llamada SIEMPRE falla
        result.Error.Code.Should().Be("User.AlreadyAnonymized");
        user.Email.Value.Should().Be("deleted-abc@anonymized.invalid"); // primer placeholder intacto
        user.PasswordHash.Value.Should().Be("decoy");
        user.DomainEvents.OfType<AccountDeleted>().Should().ContainSingle(); // sin evento duplicado
    }
}
