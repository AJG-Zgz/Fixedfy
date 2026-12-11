using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>Casos de uso US-5/D2 (spec 003): invitación de usuarios por el Admin.</summary>
public class InviteUserCommandTests
{
    private readonly InMemoryUserRepository _users = new();
    private readonly InMemoryOrganizationRepository _organizations = new();
    private readonly FakeMembershipPermissionsResolver _permissions = new(granted: true);
    private readonly FakeQuotaGuard _quotaGuard = new();
    private readonly FakePasswordHasher _hasher = new();

    private readonly Organization _organization;
    private readonly User _admin;

    public InviteUserCommandTests()
    {
        (_organization, _admin) = TestTenancy.CreateOrganization();
        _organizations.AddAsync(_organization).GetAwaiter().GetResult();
    }

    private InviteUserCommandHandler CreateHandler() =>
        new(
            _organizations,
            _users,
            _permissions,
            _quotaGuard,
            _hasher,
            TestTenancy.Clock,
            Substitute.For<IPublisher>());

    private InviteUserCommand Command(
        string email = "leo@acme.test",
        string role = "Agent",
        string password = "Temporal9$") =>
        new(_organization.Id.Value, _admin.Id.Value, email, role, password, "10.0.0.1");

    [Fact]
    public async Task Invite_ValidRequest_CreatesInvitedUserWithPasswordChangeRequired()
    {
        var result = await CreateHandler().Handle(Command(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Role.Should().Be("Agent");
        result.Value.PasswordChangeRequired.Should().BeTrue();

        var invited = await _users.FindByEmailAsync("leo@acme.test");
        invited.Should().NotBeNull();

        var membership = TestTenancy.GetMember(_organization, result.Value.UserId);
        membership.Status.Value.Should().Be("Invited");
        membership.PasswordChangeRequired.Should().BeTrue();
        membership.Role.Value.Should().Be("Agent");
    }

    /// <summary>H3: User + Membership en una sola transacción implícita.</summary>
    [Fact]
    public async Task Invite_Success_UsesSingleSaveChanges()
    {
        await CreateHandler().Handle(Command(), default);

        _organizations.SaveChangesCalls.Should().Be(1);
    }

    /// <summary>Hook de cuotas (spec §6): el guard se consulta con el tenant del token.</summary>
    [Fact]
    public async Task Invite_Success_InvokesQuotaGuardHookForTenant()
    {
        await CreateHandler().Handle(Command(), default);

        _quotaGuard.InviteChecks.Should().ContainSingle().Which.Should().Be(_organization.Id.Value);
    }

    /// <summary>H7/US-8: audit MemberInvited; H14: sin email ni contraseñas en el diff.</summary>
    [Fact]
    public async Task Invite_Success_WritesMemberInvitedAuditWithoutPii()
    {
        var audit = new RecordingAuditLogger();
        var behavior = new Behaviors.AuditingBehavior<InviteUserCommand, Result<InvitedUser>>(
            audit, _users, new FakeMembershipResolver(null), TestTenancy.Clock);

        var response = await CreateHandler().Handle(Command(), default);
        await behavior.Handle(Command(), () => Task.FromResult(response), default);

        var entry = audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("MemberInvited");
        entry.Entity.Should().Be("Membership");
        entry.TenantId.Should().Be(_organization.Id.Value);
        entry.ActorId.Should().Be(_admin.Id.Value);
        entry.EntityId.Should().Be(response.Value.UserId.ToString());
        entry.Diff.Should().Contain("10.0.0.1");
        entry.Diff.Should().NotContain("leo@acme.test").And.NotContain("Temporal9$");
    }

    /// <summary>US-4: actor sin User:Invite (p. ej. Agent) ⇒ 403 Forbidden, sin filtrar existencias.</summary>
    [Fact]
    public async Task Invite_ActorWithoutUserInvitePermission_ReturnsForbidden()
    {
        var permissions = new FakeMembershipPermissionsResolver(granted: false);
        var handler = new InviteUserCommandHandler(
            _organizations, _users, permissions, _quotaGuard, _hasher, TestTenancy.Clock,
            Substitute.For<IPublisher>());

        var result = await handler.Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.Forbidden.Code);
        permissions.Queries.Should().ContainSingle().Which.Permission.Should().Be(Authorization.Permissions.UserInvite);
        // Denegado ANTES de tocar el almacén: ni lookup de email ni guardado.
        (await _users.FindByEmailAsync("leo@acme.test")).Should().BeNull();
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    /// <summary>F-01: email ya miembro de la MISMA organización ⇒ 409 genérico.</summary>
    [Fact]
    public async Task Invite_EmailMemberOfSameOrganization_ReturnsEmailNotAvailable()
    {
        TestTenancy.AddMember(_organization, "leo@acme.test");
        await _users.AddAsync(TestUsers.CreateUser("leo@acme.test", clock: TestTenancy.Clock));

        var result = await CreateHandler().Handle(Command(), default);

        result.Error.Code.Should().Be(TenancyErrors.EmailNotAvailable.Code);
    }

    /// <summary>F-01: email de OTRA organización ⇒ el MISMO código (no revela la otra org).</summary>
    [Fact]
    public async Task Invite_EmailMemberOfOtherOrganization_ReturnsSameGenericCode()
    {
        var (otherOrg, otherAdmin) = TestTenancy.CreateOrganization("other");
        await _users.AddAsync(otherAdmin);

        var result = await CreateHandler().Handle(Command(email: "admin@acme.test"), default);

        result.Error.Code.Should().Be(TenancyErrors.EmailNotAvailable.Code);
        result.Error.Code.Should().Be(TenancyErrors.EmailNotAvailable.Code);
    }

    [Fact]
    public async Task Invite_UnknownRole_ReturnsDomainError()
    {
        var result = await CreateHandler().Handle(Command(role: "SuperAdmin"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Role.Unknown");
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    [Fact]
    public async Task Invite_WeakInitialPassword_ReturnsDomainPolicyError()
    {
        var result = await CreateHandler().Handle(Command(password: "corta"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Password.TooShort");
    }

    /// <summary>H13/F-01: la carrera de email la arbitra el índice único → mismo 409 genérico.</summary>
    [Fact]
    public async Task Invite_EmailUniqueIndexRace_ReturnsEmailNotAvailable()
    {
        _organizations.SaveChangesFailure = new UserIdentityConflictException(
            new InvalidOperationException("UX_Memberships_UserId"));

        var result = await CreateHandler().Handle(Command(), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.EmailNotAvailable.Code);
    }
}
