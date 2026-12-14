using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>US-6 (spec 004): export RGPD — secciones, auto-contención, histórico IP/UA null, 429.</summary>
public class ExportMyDataTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeRateLimiter _rateLimiter = new();
    private readonly FakeRecoveryCodeGenerator _codes = new();
    private readonly FakeRetentionStore _retentionStore = new();
    private readonly InMemoryAuditLogReader _auditReader = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    private ExportMyDataCommandHandler CreateHandler(
        User? user,
        SessionMetadataRefreshTokenStore? refreshTokens = null)
        => new(
            new TwoFactorUserRepository(user is null ? [] : [user]),
            _rateLimiter,
            refreshTokens ?? new SessionMetadataRefreshTokenStore(),
            _clock,
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            _retentionStore,
            _auditReader);

    [Fact]
    public async Task Export_ReturnsAllSectionsOfTheOwner()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        user.RecordLoginSuccess(_clock, _tenantId);
        TwoFactorTestSetup.EnableTwoFactor(user, _clock, hashes: _codes.Generate(10).Hashes);
        var organization = CreateOrganizationWithMembership(user, "Acme Soporte");
        var store = new SessionMetadataRefreshTokenStore();
        var token = TestUsers.CreateToken(user, "secret", _tenantId, _clock);
        await store.AddAsync(token);

        var handler = CreateHandler(user, store);
        var result = await handler.Handle(new ExportMyDataCommand(user.Id.Value, "10.0.0.1"), default);

        result.IsSuccess.Should().BeTrue();
        var export = result.Value;
        export.Profile.Id.Should().Be(user.Id.Value);
        export.Profile.Email.Should().Be("user@fixedfy.test");
        export.Profile.LastLoginAt.Should().Be(_clock.UtcNow);
        export.Profile.IsActive.Should().BeTrue();

        export.TwoFactor.Enabled.Should().BeTrue();
        export.TwoFactor.RecoveryCodesRemaining.Should().Be(10);

        var membership = export.Memberships.Should().ContainSingle().Subject;
        membership.OrganizationId.Should().Be(organization.Id.Value);
        membership.OrganizationName.Should().Be("Acme Soporte");
        membership.Role.Should().Be("Agent");
        membership.Status.Should().Be("Active");

        export.Sessions.Should().ContainSingle();
        export.Sessions[0].CreatedAt.Should().Be(_clock.UtcNow);
        export.Sessions[0].RevokedAt.Should().BeNull();

        // El export jamás incluye material de autenticación (prohibición spec §3): solo resumen.
        export.TwoFactor.ToString().Should().NotContain("MAC:");
    }

    [Fact]
    public async Task Export_AuditEntries_PassThroughWithIpAndUa()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var within365d = new AuditTrailEntry("LoginSuccess", "User", user.Id.Value.ToString(),
            _clock.UtcNow, "10.0.0.1", "agent");
        var historic = new AuditTrailEntry("LoginSuccess", "User", user.Id.Value.ToString(),
            _clock.UtcNow.Subtract(TimeSpan.FromDays(400)), null, null); // S-02: históricos NULL
        _auditReader.Entries.AddRange([within365d, historic]);

        var result = await CreateHandler(user).Handle(new ExportMyDataCommand(user.Id.Value), default);

        result.Value.AuditEntries.Should().HaveCount(2);
        result.Value.AuditEntries.Should().Contain(within365d);
        result.Value.AuditEntries.Should().Contain(historic);
        result.Value.AuditEntries.Single(entry => entry.OccurredAt == historic.OccurredAt)
            .IpAddress.Should().BeNull();
    }

    [Fact]
    public async Task Export_IsSelfContained_NeverIncludesOtherUsersData()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        var otherUser = TwoFactorTestSetup.CreateUser(_clock, "other@fixedfy.test");
        _retentionStore.Organizations[_tenantId] = CreateOrganizationWithMembership(user, "Acme Soporte", otherUser);
        _auditReader.Resolver = actorId =>
            actorId == user.Id.Value
                ? [new AuditTrailEntry("Logout", "User", user.Id.Value.ToString(), _clock.UtcNow, null, null)]
                : [new AuditTrailEntry("LoginSuccess", "User", otherUser.Id.Value.ToString(), _clock.UtcNow, null, null)];

        var result = await CreateHandler(user).Handle(new ExportMyDataCommand(user.Id.Value), default);

        result.Value.Memberships.Should().OnlyContain(entry => entry.OrganizationName == "Acme Soporte");
        result.Value.AuditEntries.Should().OnlyContain(entry => entry.EntityId == user.Id.Value.ToString());
        result.Value.Profile.Id.Should().Be(user.Id.Value);
    }

    [Fact]
    public async Task Export_UnknownActor_Returns401()
    {
        var result = await CreateHandler(null).Handle(new ExportMyDataCommand(Guid.NewGuid()), default);

        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
    }

    [Fact]
    public async Task Export_RateLimit_Returns429_UserPartitionOnly()
    {
        var user = TwoFactorTestSetup.CreateUser(_clock);
        _rateLimiter.Decision = RateLimitDecision.Deny(TimeSpan.FromMinutes(20));

        var result = await CreateHandler(user).Handle(new ExportMyDataCommand(user.Id.Value), default);

        result.Error.Code.Should().Be(AuthErrors.RateLimitExceeded.Code);
        _rateLimiter.Keys.Should().ContainSingle().Which.Should().Be(RateLimitKeys.ExportUser(user.Id.Value));
    }

    /// <summary>Fake de organización con la membership del usuario exportador (y opcionalmente otro miembro).</summary>
    private Organization CreateOrganizationWithMembership(User user, string name, params User[] otherMembers)
    {
        var organization = Organization.Provision(name, "slug-" + name.Replace(" ", string.Empty).ToLowerInvariant(), null, _clock).Value;
        var status = MembershipStatus.Active;
        Assert.True(organization.AddMembership(user.Id, Role.Agent, status, false, _clock).IsSuccess);
        foreach (var other in otherMembers)
        {
            Assert.True(organization.AddMembership(other.Id, Role.Reporter, status, false, _clock).IsSuccess);
        }

        _retentionStore.Organizations[organization.Id.Value] = organization;
        return organization;
    }
}
