using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Behaviors;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Application.Identity.Tokens;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>
/// Auditoría de tenancy (US-8/H7/H14): acciones canónicas, entity Membership/Organization según
/// acción, diff solo metadatos (ip, user-agent, rol/estado anterior→nuevo, motivo) y truncado.
/// </summary>
public class TenancyAuditingBehaviorTests
{
    private readonly RecordingAuditLogger _audit = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    private (Organization Org, User Admin) _tenancy;

    public TenancyAuditingBehaviorTests()
    {
        _tenancy = TestTenancy.CreateOrganization();
    }

    [Fact]
    public async Task Provision_Failure_WritesFailedActionWithReason()
    {
        var behavior = new AuditingBehavior<ProvisionOrganizationCommand, Result<ProvisionedOrganization>>(
            _audit, new InMemoryUserRepository(), new FakeMembershipResolver(null), _clock);

        await behavior.Handle(
            new ProvisionOrganizationCommand("Acme", "acme", "ana@acme.test", "S3gura!2026", "10.0.0.1", "agent"),
            () => Task.FromResult(Result.Failure<ProvisionedOrganization>(TenancyErrors.SlugTaken)),
            default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("OrganizationProvisionedFailed");
        entry.TenantId.Should().BeNull();
        entry.Diff.Should().Contain(TenancyErrors.SlugTaken.Code);
    }

    /// <summary>CO-011 + S-3 (AUD-01): el diff capado entra en el límite de columna y sigue
    /// siendo JSON parseable (el valor largo queda capado, no el documento cortado a ciegas).</summary>
    [Fact]
    public async Task Provision_OverlongUserAgent_TruncatesDiffToColumnLimit()
    {
        var behavior = new AuditingBehavior<ProvisionOrganizationCommand, Result<ProvisionedOrganization>>(
            _audit, new InMemoryUserRepository(), new FakeMembershipResolver(null), _clock);

        await behavior.Handle(
            new ProvisionOrganizationCommand("Acme", "acme", "ana@acme.test", "S3gura!2026", "10.0.0.1", new string('x', 3000)),
            () => Task.FromResult(Result.Failure<ProvisionedOrganization>(TenancyErrors.SlugTaken)),
            default);

        var entry = _audit.Entries.Single();
        entry.Diff!.Length.Should().BeLessOrEqualTo(AuditingBehavior<ProvisionOrganizationCommand, Result<ProvisionedOrganization>>.MaxDiffLength);
        using var document = System.Text.Json.JsonDocument.Parse(entry.Diff!); // JSON-safe: no lanza
        document.RootElement.GetProperty("failureReason").GetString().Should().Be(TenancyErrors.SlugTaken.Code);
    }

    [Fact]
    public async Task Invite_Failure_DoesNotLeakEmailInDiff()
    {
        var behavior = new AuditingBehavior<InviteUserCommand, Result<InvitedUser>>(
            _audit, new InMemoryUserRepository(), new FakeMembershipResolver(null), _clock);
        var command = new InviteUserCommand(
            _tenancy.Org.Id.Value, _tenancy.Admin.Id.Value, "leo@acme.test", "Agent", "Temporal9$", "10.0.0.1");

        await behavior.Handle(
            command,
            () => Task.FromResult(Result.Failure<InvitedUser>(TenancyErrors.EmailNotAvailable)),
            default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("MemberInvitedFailed");
        entry.Entity.Should().Be("Membership");
        entry.TenantId.Should().Be(_tenancy.Org.Id.Value);
        entry.ActorId.Should().Be(_tenancy.Admin.Id.Value);
        entry.Diff.Should().Contain(TenancyErrors.EmailNotAvailable.Code);
        entry.Diff.Should().NotContain("leo@acme.test").And.NotContain("Temporal9$");
    }

    [Fact]
    public async Task Manage_RoleOnlyChange_WritesMemberRoleChanged()
    {
        var behavior = new AuditingBehavior<ManageUserCommand, Result<ManagedUser>>(
            _audit, Substitute.For<IUserRepository>(), new FakeMembershipResolver(null), _clock);
        var response = Result.Success(new ManagedUser(
            Guid.NewGuid(), "Reporter", "Active", PasswordChangeRequired: false,
            PreviousRole: "Agent", PreviousStatus: null));

        await behavior.Handle(
            new ManageUserCommand(_tenancy.Org.Id.Value, _tenancy.Admin.Id.Value, response.Value.UserId, Role: "Reporter"),
            () => Task.FromResult(response),
            default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("MemberRoleChanged");
        entry.Diff.Should().Contain("Agent").And.Contain("Reporter");
        // El campo de estado no pedido no aparece como cambio (null serializado, sin previo).
        entry.Diff.Should().NotContain("\"previousStatus\":\"");
    }

    [Fact]
    public async Task Manage_Failure_WritesFailedActionWithoutTargetDataLeak()
    {
        var behavior = new AuditingBehavior<ManageUserCommand, Result<ManagedUser>>(
            _audit, Substitute.For<IUserRepository>(), new FakeMembershipResolver(null), _clock);
        var target = Guid.NewGuid();

        await behavior.Handle(
            new ManageUserCommand(_tenancy.Org.Id.Value, _tenancy.Admin.Id.Value, target, Status: "active"),
            () => Task.FromResult(Result.Failure<ManagedUser>(TenancyErrors.UserNotFound)),
            default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("MemberManageFailed");
        entry.Diff.Should().Contain(TenancyErrors.UserNotFound.Code);
    }

    [Fact]
    public async Task ChangeOwnPassword_Failure_TenantDerivedFromMembership()
    {
        var tenant = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var resolver = new FakeMembershipResolver(TestMemberships.Active(tenant));
        var behavior = new AuditingBehavior<ChangeOwnPasswordCommand, Result<PasswordChanged>>(
            _audit, new InMemoryUserRepository(), resolver, _clock);

        await behavior.Handle(
            new ChangeOwnPasswordCommand(userId, "WrongPass1!", "NewSecret9!", "10.0.0.1"),
            () => Task.FromResult(Result.Failure<PasswordChanged>(AuthErrors.InvalidCredentials)),
            default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("FirstPasswordChangeFailed");
        // S02 análogo: usuario real ⇒ tenant por membership (H7), actor presente.
        entry.TenantId.Should().Be(tenant);
        entry.ActorId.Should().Be(userId);
        entry.Diff.Should().Contain(AuthErrors.InvalidCredentials.Code);
        // H14: ni la contraseña actual ni la nueva ni el email.
        entry.Diff.Should().NotContain("WrongPass1!").And.NotContain("NewSecret9!");
    }
}
