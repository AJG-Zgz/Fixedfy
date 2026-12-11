using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Security;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>Casos de uso US-6 (spec 003): primer cambio de contraseña obligatorio.</summary>
public class ChangeOwnPasswordCommandTests
{
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakePasswordHasher _hasher = new();
    private readonly InMemoryUserRepository _users = new();
    private readonly InMemoryOrganizationRepository _organizations = new();
    private readonly InMemoryRefreshTokenStore _tokens = new();

    private readonly Organization _organization;
    private readonly User _member;
    private readonly Membership _membership;
    private readonly FakeMembershipResolver _membershipResolver;

    private const string CurrentPassword = "Secret123!";
    private const string NewPassword = "NewSecret9!";

    public ChangeOwnPasswordCommandTests()
    {
        (_organization, _) = TestTenancy.CreateOrganization();

        // Miembro Invitado con contraseña temporal: el caso de uso principal de US-6.
        _member = TestUsers.CreateUser("leo@acme.test", CurrentPassword, _clock);
        _organization.AddMembership(
            _member.Id, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, _clock);
        _membership = TestTenancy.GetMember(_organization, _member.Id.Value);

        _users.AddAsync(_member).GetAwaiter().GetResult();
        _organizations.AddAsync(_organization).GetAwaiter().GetResult();

        // El snapshot fiel (MembershipId real) es requisito del caso de uso.
        _membershipResolver = new FakeMembershipResolver(TestTenancy.SnapshotOf(_organization, _membership));
    }

    private ChangeOwnPasswordCommandHandler CreateHandler(IRateLimiter rateLimiter) =>
        new(
            _users,
            _organizations,
            _membershipResolver,
            _hasher,
            _tokens,
            rateLimiter,
            _clock,
            Substitute.For<IPublisher>(),
            Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

    private ChangeOwnPasswordCommand Command(
        Guid? userId = null,
        string current = CurrentPassword,
        string newPassword = NewPassword,
        string ip = "10.0.0.1") =>
        new(userId ?? _member.Id.Value, current, newPassword, ip);

    [Fact]
    public async Task Change_InvitedMember_CompletesFirstPasswordChange()
    {
        var secret = RefreshTokenSecret.Create();
        await _tokens.AddAsync(TestUsers.CreateToken(_member, secret, _organization.Id.Value, _clock));

        var result = await CreateHandler(new FakeRateLimiter()).Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.UserId.Should().Be(_member.Id.Value);
        result.Value.TenantId.Should().Be(_organization.Id.Value);
        result.Value.MembershipId.Should().Be(_membership.Id.Value);

        // Hash sustituido (jamás la contraseña en claro).
        _member.PasswordHash.Value.Should().Be(_hasher.Hash(NewPassword));

        // Membership: flag limpiado y paso a Active con ActivatedAt estampada.
        _membership.PasswordChangeRequired.Should().BeFalse();
        _membership.Status.Value.Should().Be("Active");
        _membership.ActivatedAt.Should().Be(_clock.UtcNow);

        // TODOS los refresh tokens del usuario revocados (la petición no viaja con refresh).
        _tokens.Tokens.Should().OnlyContain(token => token.IsRevoked);
        _tokens.Tokens.Single().RevokedReason.Should().Be("FirstPasswordChange");
    }

    [Fact]
    public async Task Change_Success_UsesSingleSaveChanges()
    {
        await CreateHandler(new FakeRateLimiter()).Handle(Command(), default);

        _organizations.SaveChangesCalls.Should().Be(1);
    }

    /// <summary>US-8/H7: audit FirstPasswordChanged; H14: sin contraseñas ni email en diff.</summary>
    [Fact]
    public async Task Change_Success_WritesFirstPasswordChangedAuditWithoutPii()
    {
        var audit = new RecordingAuditLogger();
        var behavior = new Behaviors.AuditingBehavior<ChangeOwnPasswordCommand, Result<PasswordChanged>>(
            audit, _users, _membershipResolver, _clock);

        var response = await CreateHandler(new FakeRateLimiter()).Handle(Command(), default);
        await behavior.Handle(Command(), () => Task.FromResult(response), default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("FirstPasswordChanged");
        entry.Entity.Should().Be("Membership");
        entry.TenantId.Should().Be(_organization.Id.Value);
        entry.ActorId.Should().Be(_member.Id.Value);
        entry.EntityId.Should().Be(_membership.Id.Value.ToString());
        entry.Diff.Should().Contain("10.0.0.1");
        entry.Diff.Should().NotContain(CurrentPassword)
            .And.NotContain(NewPassword)
            .And.NotContain("leo@acme.test");
    }

    /// <summary>401 sin lockout: el lockout de 002 no aplica a este flujo (US-6).</summary>
    [Fact]
    public async Task Change_WrongCurrentPassword_ReturnsCredentialsErrorWithoutLockout()
    {
        var result = await CreateHandler(new FakeRateLimiter()).Handle(Command(current: "WrongPass1!"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code);
        // Nada cambió: ni hash, ni membership, ni contador de lockout del login.
        _member.PasswordHash.Value.Should().Be(_hasher.Hash(CurrentPassword));
        _membership.PasswordChangeRequired.Should().BeTrue();
        _member.AccessFailedCount.Should().Be(0);
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Change_WeakNewPassword_ReturnsDomainPolicyError()
    {
        var result = await CreateHandler(new FakeRateLimiter()).Handle(Command(newPassword: "corta"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Password.TooShort");
        _membership.PasswordChangeRequired.Should().BeTrue();
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    /// <summary>Membership sin flag: el endpoint solo completa el PRIMER cambio obligatorio.</summary>
    [Fact]
    public async Task Change_MemberWithoutPasswordChangeRequired_ReturnsDomainError()
    {
        var activeMember = TestUsers.CreateUser("active@acme.test", CurrentPassword, _clock);
        _organization.AddMembership(activeMember.Id, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, _clock);
        await _users.AddAsync(activeMember);
        var activeMembership = TestTenancy.GetMember(_organization, activeMember.Id.Value);
        var resolver = new FakeMembershipResolver(TestTenancy.SnapshotOf(_organization, activeMembership));

        var handler = new ChangeOwnPasswordCommandHandler(
            _users, _organizations, resolver, _hasher, _tokens, new FakeRateLimiter(), _clock,
            Substitute.For<IPublisher>(), Microsoft.Extensions.Options.Options.Create(new AuthOptions()));

        var result = await handler.Handle(Command(userId: activeMember.Id.Value), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Membership.PasswordChangeNotRequired");
    }

    /// <summary>H1: usuario sin membership usable ⇒ 403 NoActiveMembership.</summary>
    [Fact]
    public async Task Change_UserWithoutMembership_ReturnsNoActiveMembership()
    {
        var orphan = TestUsers.CreateUser("orphan@acme.test", CurrentPassword, _clock);
        await _users.AddAsync(orphan);

        var result = await CreateHandler(new FakeRateLimiter()).Handle(
            Command(userId: orphan.Id.Value), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuthErrors.NoActiveMembership.Code);
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Change_RateLimiterUnavailable_FailsClosed()
    {
        var limiter = new FakeRateLimiter { Failure = new RateLimiterUnavailableException() };

        var result = await CreateHandler(limiter).Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.RateLimiterUnavailable.Code);
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    /// <summary>F-07 (doble partición): cada intento consulta usuario E IP (2 llamadas).</summary>
    [Fact]
    public async Task Change_EachAttempt_ChecksUserAndIpPartitions()
    {
        var limiter = new FakeRateLimiter();

        await CreateHandler(limiter).Handle(Command(), default);

        limiter.Calls.Should().Be(2);
        limiter.Keys[0].Should().Be($"ratelimit:change-password:user:{_member.Id.Value}");
        limiter.Keys[1].Should().Be("ratelimit:change-password:ip:10.0.0.1");
    }

    /// <summary>F-07: la partición por USUARIO bloquea aunque llegue desde IPs nuevas.</summary>
    [Fact]
    public async Task Change_SixAttemptsSameUserDifferentIps_SixthBlockedByUserPartition()
    {
        var limiter = new CountingRateLimiter();
        var handler = CreateHandler(limiter);

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var result = await handler.Handle(Command(current: "WrongPass1!", ip: $"10.0.0.{attempt}"), default);
            result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code, $"intento {attempt}");
        }

        var sixth = await handler.Handle(Command(current: "WrongPass1!", ip: "10.1.1.1"), default);

        sixth.Error.Code.Should().Be(TenancyErrors.RateLimitExceeded.Code);
    }

    /// <summary>F-07: la partición por IP bloquea aunque cambie el usuario (fuerza bruta de
    /// currentPassword contra varias cuentas desde la misma IP).</summary>
    [Fact]
    public async Task Change_SixAttemptsSameIpDifferentUsers_SixthBlockedByIpPartition()
    {
        var limiter = new CountingRateLimiter();
        var handler = CreateHandler(limiter);

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var result = await handler.Handle(Command(userId: Guid.NewGuid()), default);
            result.Error.Code.Should().Be(AuthErrors.InvalidCredentials.Code, $"intento {attempt}");
        }

        var sixth = await handler.Handle(Command(userId: Guid.NewGuid()), default);

        sixth.Error.Code.Should().Be(TenancyErrors.RateLimitExceeded.Code);
    }
}
