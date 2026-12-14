using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>US-7 (spec 004): DELETE /me — anonimización transaccional, último admin 422, 0 memberships.</summary>
public class DeleteMyAccountTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly FakeRecoveryCodeGenerator _codes = new();
    private readonly FakeRetentionStore _retentionStore = new();
    private readonly FakeIpContext _ipContext = new("10.0.0.1", "agent");
    private readonly Guid _tenantId = Guid.NewGuid();

    private DeleteMyAccountCommandHandler CreateHandler(
        User? user,
        TwoFactorUserRepository? repository = null,
        SessionMetadataRefreshTokenStore? store = null,
        FakeTotpVerifier? totp = null)
    {
        totp ??= new FakeTotpVerifier { ValidSecret = "BASE32SECRET", ValidCode = "123456" };
        return new(
            repository ?? new TwoFactorUserRepository(user is null ? [] : [user]),
            _rateLimiter,
            new FakePasswordHasher(),
            _retentionStore,
            store ?? new SessionMetadataRefreshTokenStore(),
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            new FakeSecretProtector(),
            totp,
            _codes);
    }

    /// <summary>
    /// Organización SIEMPRE con un admin activo (invariante de 003): si el usuario es el admin
    /// (rol TenantAdmin) él es el fundador; si no, se crea un fundador admin aparte para que la
    /// transición Deactivated de SU membership sea legítima.
    /// </summary>
    private Organization AddOrganization(User user, string name = "Acme Soporte", string role = "Agent")
    {
        var slug = "slug-" + name.Replace(" ", string.Empty).ToLowerInvariant();
        var founder = string.Equals(role, "TenantAdmin", StringComparison.Ordinal)
            ? user
            : TwoFactorTestSetup.CreateUser(_clock, $"admin-{slug}@fixedfy.test");
        var organization = Organization.Provision(name, slug, founder.Id, _clock).Value;
        if (!string.Equals(role, "TenantAdmin", StringComparison.Ordinal))
        {
            Assert.True(organization
                .AddMembership(user.Id, Role.Create(role).Value, MembershipStatus.Active, false, _clock).IsSuccess);
        }

        _retentionStore.Organizations[organization.Id.Value] = organization;
        return organization;
    }

    [Fact]
    public async Task Delete_Success_AnonymizesDeactivatesAndRevokesInSingleSave()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var originalHash = user.PasswordHash.Value;
        var repository = new TwoFactorUserRepository(user);
        var organization = AddOrganization(user);
        var store = new SessionMetadataRefreshTokenStore();
        await store.AddAsync(TestUsers.CreateToken(user, "secret", _tenantId, _clock));
        var handler = CreateHandler(user, repository, store);

        var result = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!", IpAddress: "10.0.0.1"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TenantId.Should().Be(organization.Id.Value);

        // Anonimización en sitio (US-7): placeholder, hash señuelo, inactivo, marcador.
        user.Email.Value.Should().Be($"deleted-{user.Id.Value:N}@anonymized.invalid");
        user.PasswordHash.Value.Should().NotBe(originalHash);
        user.IsActive.Should().BeFalse();
        user.IsAnonymized.Should().BeTrue();
        user.TwoFactorSecret.Should().BeNull();

        // Membership desactivada VÍA LA RAÍZ (H-08) con DeactivatedAt fijado.
        organization.Memberships.Single(m => m.UserId == user.Id).Status.Value.Should().Be("Deactivated");
        organization.Memberships.Single(m => m.UserId == user.Id).DeactivatedAt.Should().Be(_clock.UtcNow);

        // Sesiones revocadas y boundary H3: UN solo commit.
        store.Tokens.Should().ContainSingle().Which.IsRevoked.Should().BeTrue();
        repository.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task Delete_LastActiveAdmin_Returns422AndMutatesNothing()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var organization = AddOrganization(user, role: "TenantAdmin"); // único admin activo
        var repository = new TwoFactorUserRepository(user);
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!"), default);

        result.Error.Code.Should().Be("Organization.LastActiveAdmin"); // 422 en Api (H-17)
        user.IsAnonymized.Should().BeFalse();
        user.IsActive.Should().BeTrue();
        organization.Memberships.Single(m => m.UserId == user.Id).Status.Value.Should().Be("Active");
        repository.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Delete_AdminWithOtherActiveAdmin_Succeeds()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var organization = AddOrganization(user, role: "TenantAdmin");
        var otherAdmin = TwoFactorTestSetup.CreateUser(_clock, "other-admin@fixedfy.test");
        Assert.True(organization
            .AddMembership(otherAdmin.Id, Role.TenantAdmin, MembershipStatus.Active, false, _clock).IsSuccess);
        var handler = CreateHandler(user);

        var result = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!"), default);

        result.IsSuccess.Should().BeTrue();
        user.IsAnonymized.Should().BeTrue();
    }

    [Fact]
    public async Task Delete_WithZeroMemberships_OnlyAnonymizes()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var repository = new TwoFactorUserRepository(user);
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TenantId.Should().BeNull(); // sin membership ⇒ tenant null (actor GUID en audit)
        user.IsAnonymized.Should().BeTrue();
        user.Email.Value.Should().StartWith("deleted-");
        repository.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task Delete_AlreadyInactiveUser_StillWorks()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var repository = new TwoFactorUserRepository(user);
        user.Deactivate();
        AddOrganization(user);
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!"), default);

        result.IsSuccess.Should().BeTrue(); // self-service también para cuentas ya inactivas
        user.IsAnonymized.Should().BeTrue();
    }

    [Fact]
    public async Task Delete_WrongPassword_Returns401AndMutatesNothing()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var repository = new TwoFactorUserRepository(user);
        AddOrganization(user);
        var handler = CreateHandler(user, repository);

        var result = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "WrongPass1!"), default);

        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        user.IsAnonymized.Should().BeFalse();
        repository.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Delete_WithTwoFactor_RequiresValidCode()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var repository = new TwoFactorUserRepository(user);
        AddOrganization(user);
        TwoFactorTestSetup.EnableTwoFactor(user, _clock, hashes: _codes.Generate(10).Hashes);
        var handler = CreateHandler(user, repository);

        var invalid = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!", "999999"), default);
        invalid.Error.Code.Should().Be(AuthErrors.TwoFactorCodeInvalid.Code);
        user.IsAnonymized.Should().BeFalse();

        var validCode = _codes.Blocks.Single().PlaintextCodes[0];
        var valid = await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!", validCode), default);
        valid.IsSuccess.Should().BeTrue();
        user.IsAnonymized.Should().BeTrue();
    }

    /// <summary>H3: fallo del commit ⇒ excepción explícita y NADA persistido (rollback del patrón).</summary>
    [Fact]
    public async Task Delete_SaveChangesFailure_RollsBackNothingPersisted()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var repository = new TwoFactorUserRepository(user)
        {
            SaveChangesFailure = new UserConcurrencyException(),
        };
        AddOrganization(user);
        var handler = CreateHandler(user, repository);

        var act = async () => await handler.Handle(
            new DeleteMyAccountCommand(user.Id.Value, "Secret123!"), default);

        await act.Should().ThrowAsync<UserConcurrencyException>();
        user.IsAnonymized.Should().BeTrue(); // mutación en memoria descartada (contexto disposed)
        repository.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task Delete_RateLimit_Returns429_UserPartitionOnly()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromHours(1));
        var handler = CreateHandler(user);

        var result = await handler.Handle(new DeleteMyAccountCommand(user.Id.Value, "Secret123!"), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        _rateLimiter.Keys.Should().ContainSingle().Which.Should()
            .Be(RateLimitKeys.DeleteAccountUser(user.Id.Value));
    }
}
