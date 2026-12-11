using Fixedfy.Domain.Identity.Events;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Tests de la raíz Organization (spec 003, T1): aprovisionamiento, gestión de miembros,
/// invariante de último admin sobre la COMBINACIÓN resultante (H11) y eventos de dominio.
/// </summary>
public class OrganizationTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TestClock Clock = new(FixedNow);

    private static (Organization Org, UserId Founder) CreateOrgWithFounder(string slug = "acme")
    {
        var founder = UserId.From(Guid.NewGuid());
        var org = Organization.Provision("Acme Soporte", slug, founder, Clock).Value;
        return (org, founder);
    }

    private static Membership MembershipOf(Organization org, UserId userId) =>
        org.Memberships.Single(membership => membership.UserId.Equals(userId));

    // ------------------------------------------------------------------ Provision

    [Fact]
    public void Organization_Provision_WithFounder_CreatesActiveOrgWithAdminMembership()
    {
        var founder = UserId.From(Guid.NewGuid());

        var result = Organization.Provision("Acme Soporte", "acme", founder, Clock);

        result.IsSuccess.Should().BeTrue();
        var org = result.Value;
        org.IsActive.Should().BeTrue();
        org.Name.Should().Be("Acme Soporte");
        org.Slug.Value.Should().Be("acme");
        org.CreatedAt.Should().Be(FixedNow);
        org.Memberships.Should().HaveCount(1);

        var founderMembership = org.Memberships.Single();
        founderMembership.UserId.Should().Be(founder);
        founderMembership.Role.Should().Be(Role.TenantAdmin);
        founderMembership.Status.Should().Be(MembershipStatus.Active);
        founderMembership.PasswordChangeRequired.Should().BeFalse();
        founderMembership.ActivatedAt.Should().Be(FixedNow);
        founderMembership.OrganizationId.Should().Be(org.Id);
    }

    [Fact]
    public void Organization_Provision_WithoutFounder_CreatesOrgWithoutMemberships()
    {
        var result = Organization.Provision("Acme Soporte", "acme", founderUserId: null, Clock);

        result.IsSuccess.Should().BeTrue();
        result.Value.Memberships.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("x", 121)]
    public void Organization_Provision_InvalidName_ReturnsFailure(string name, int? padTo = null)
    {
        if (padTo is not null)
            name = name.PadRight(padTo.Value, 'x');

        var result = Organization.Provision(name, "acme", null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.InvalidName");
    }

    [Theory]
    [InlineData("AB", "Slug.TooShort")]
    [InlineData("api", "Slug.Reserved")]
    [InlineData("ac me", "Slug.InvalidFormat")]
    public void Organization_Provision_InvalidSlug_ReturnsFailureWithSlugError(string slug, string expectedCode)
    {
        var result = Organization.Provision("Acme", slug, null, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedCode);
    }

    [Fact]
    public void Organization_Provision_EmitsOrganizationProvisionedEvent()
    {
        var founder = UserId.From(Guid.NewGuid());

        var org = Organization.Provision("Acme Soporte", "acme", founder, Clock).Value;

        var @event = org.DomainEvents.OfType<OrganizationProvisioned>().Should().ContainSingle().Subject;
        @event.OrganizationId.Should().Be(org.Id);
        @event.Name.Should().Be("Acme Soporte");
        @event.Slug.Should().Be("acme");
        @event.FounderUserId.Should().Be(founder);
        @event.OccurredAt.Should().Be(FixedNow);
    }

    // ------------------------------------------------------------------ AddMembership

    [Fact]
    public void Organization_AddMembership_Invited_CreatesMembershipAndEmitsMemberInvited()
    {
        var (org, _) = CreateOrgWithFounder();
        org.ClearDomainEvents();
        var newUser = UserId.From(Guid.NewGuid());

        var result = org.AddMembership(newUser, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, Clock);

        result.IsSuccess.Should().BeTrue();
        var membership = MembershipOf(org, newUser);
        membership.Status.Should().Be(MembershipStatus.Invited);
        membership.Role.Should().Be(Role.Agent);
        membership.PasswordChangeRequired.Should().BeTrue();
        membership.ActivatedAt.Should().BeNull();
        membership.CreatedAt.Should().Be(FixedNow);

        var invited = org.DomainEvents.OfType<MemberInvited>().Should().ContainSingle().Subject;
        invited.UserId.Should().Be(newUser);
        invited.Role.Should().Be("Agent");
        invited.PasswordChangeRequired.Should().BeTrue();
        org.DomainEvents.OfType<MemberActivated>().Should().BeEmpty(); // nace Invited: solo MemberInvited
    }

    [Fact]
    public void Organization_AddMembership_Active_EmitsInvitedAndActivated()
    {
        var (org, _) = CreateOrgWithFounder();
        org.ClearDomainEvents();
        var newUser = UserId.From(Guid.NewGuid());

        org.AddMembership(newUser, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, Clock);

        org.DomainEvents.OfType<MemberInvited>().Should().ContainSingle();
        org.DomainEvents.OfType<MemberActivated>().Should().ContainSingle();
    }

    [Fact]
    public void Organization_AddMembership_DuplicateUser_ReturnsFailure()
    {
        var (org, founder) = CreateOrgWithFounder();

        var result = org.AddMembership(founder, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.UserAlreadyMember");
        org.Memberships.Should().HaveCount(1);
    }

    [Fact]
    public void Organization_AddMembership_DeactivatedInitialStatus_ReturnsFailure()
    {
        var (org, _) = CreateOrgWithFounder();
        var initialCount = org.Memberships.Count;

        var result = org.AddMembership(UserId.From(Guid.NewGuid()), Role.Agent, MembershipStatus.Deactivated, passwordChangeRequired: false, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.InvalidInitialStatus");
        org.Memberships.Should().HaveCount(initialCount);
    }

    // ------------------------------------------------------------------ Transiciones de Membership (vía raíz)

    [Fact]
    public void Organization_SetStatus_InvitedToActive_SucceedsAndEmitsMemberActivated()
    {
        var (org, _) = CreateOrgWithFounder();
        var invited = UserId.From(Guid.NewGuid());
        org.AddMembership(invited, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, Clock);
        var membershipId = MembershipOf(org, invited).Id;
        org.ClearDomainEvents();

        var result = org.SetStatus(membershipId, MembershipStatus.Active, Clock);

        result.IsSuccess.Should().BeTrue();
        var membership = MembershipOf(org, invited);
        membership.Status.Should().Be(MembershipStatus.Active);
        membership.ActivatedAt.Should().Be(FixedNow);
        membership.PasswordChangeRequired.Should().BeTrue(); // se mantiene hasta el primer cambio (US-5)

        var activated = org.DomainEvents.OfType<MemberActivated>().Should().ContainSingle().Subject;
        activated.MembershipId.Should().Be(membershipId);
    }

    [Fact]
    public void Organization_SetStatus_ActiveToDeactivated_SucceedsAndEmitsMemberDeactivated()
    {
        var (org, _) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var membershipId = MembershipOf(org, agent).Id;
        org.ClearDomainEvents();

        var result = org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);

        result.IsSuccess.Should().BeTrue();
        MembershipOf(org, agent).Status.Should().Be(MembershipStatus.Deactivated);
        org.DomainEvents.OfType<MemberDeactivated>().Should().ContainSingle();
    }

    [Fact]
    public void Organization_SetStatus_DeactivatedToActive_KeepsOriginalActivatedAt()
    {
        var (org, _) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var membershipId = MembershipOf(org, agent).Id;
        var firstActivation = MembershipOf(org, agent).ActivatedAt;
        org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);
        org.ClearDomainEvents();

        var laterClock = new TestClock(FixedNow.AddDays(7));
        var result = org.SetStatus(membershipId, MembershipStatus.Active, laterClock);

        result.IsSuccess.Should().BeTrue();
        var membership = MembershipOf(org, agent);
        membership.Status.Should().Be(MembershipStatus.Active);
        membership.ActivatedAt.Should().Be(firstActivation); // el re-alta no sobreescribe el primer alta
        org.DomainEvents.OfType<MemberActivated>().Should().ContainSingle();
    }

    [Fact]
    public void Organization_SetStatus_DeactivatedToActive_KeepsPasswordChangeRequired()
    {
        var (org, _) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: true, Clock);
        var membershipId = MembershipOf(org, agent).Id;
        org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);

        var result = org.SetStatus(membershipId, MembershipStatus.Active, Clock);

        result.IsSuccess.Should().BeTrue();
        var membership = MembershipOf(org, agent);
        membership.PasswordChangeRequired.Should().BeTrue(); // conservado: nunca completó el primer cambio
    }

    [Fact]
    public void Organization_SetStatus_DeactivateInvitedMember_ReturnsFailure()
    {
        var (org, _) = CreateOrgWithFounder();
        var invited = UserId.From(Guid.NewGuid());
        org.AddMembership(invited, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, Clock);
        var membershipId = MembershipOf(org, invited).Id;

        var result = org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Membership.InvalidTransition");
        MembershipOf(org, invited).Status.Should().Be(MembershipStatus.Invited);
    }

    [Fact]
    public void Organization_SetStatus_BackToInvited_ReturnsFailure()
    {
        var (org, _) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var membershipId = MembershipOf(org, agent).Id;

        var result = org.SetStatus(membershipId, MembershipStatus.Invited, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Membership.InvalidTransition");
        MembershipOf(org, agent).Status.Should().Be(MembershipStatus.Active);
    }

    [Fact]
    public void Organization_SetStatus_SameStatus_IsIdempotentWithoutNewEvents()
    {
        var (org, founder) = CreateOrgWithFounder();
        var membershipId = MembershipOf(org, founder).Id;
        var eventsBefore = org.DomainEvents.Count;

        var result = org.SetStatus(membershipId, MembershipStatus.Active, Clock);

        result.IsSuccess.Should().BeTrue();
        org.DomainEvents.Count.Should().Be(eventsBefore);
    }

    [Fact]
    public void Organization_SetStatus_UnknownMembership_ReturnsFailure()
    {
        var (org, _) = CreateOrgWithFounder();

        var result = org.SetStatus(MembershipId.From(Guid.NewGuid()), MembershipStatus.Deactivated, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.MembershipNotFound");
    }

    // ------------------------------------------------------------------ ChangeRole

    [Fact]
    public void Organization_ChangeRole_OnActiveMember_SucceedsAndEmitsMemberRoleChanged()
    {
        var (org, _) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var membershipId = MembershipOf(org, agent).Id;
        org.ClearDomainEvents();

        var result = org.ChangeRole(membershipId, Role.Reporter, Clock);

        result.IsSuccess.Should().BeTrue();
        MembershipOf(org, agent).Role.Should().Be(Role.Reporter);

        var changed = org.DomainEvents.OfType<MemberRoleChanged>().Should().ContainSingle().Subject;
        changed.PreviousRole.Should().Be("Agent");
        changed.NewRole.Should().Be("Reporter");
        changed.MembershipId.Should().Be(membershipId);
    }

    [Fact]
    public void Organization_ChangeRole_OnInvitedMember_Succeeds()
    {
        var (org, _) = CreateOrgWithFounder();
        var invited = UserId.From(Guid.NewGuid());
        org.AddMembership(invited, Role.Reporter, MembershipStatus.Invited, passwordChangeRequired: true, Clock);
        var membershipId = MembershipOf(org, invited).Id;
        org.ClearDomainEvents();

        var result = org.ChangeRole(membershipId, Role.Agent, Clock);

        result.IsSuccess.Should().BeTrue(); // fijar rol antes de activar (spec §5)
        MembershipOf(org, invited).Role.Should().Be(Role.Agent);
        org.DomainEvents.OfType<MemberRoleChanged>().Should().ContainSingle();
    }

    [Fact]
    public void Organization_ChangeRole_OnDeactivatedMember_ReturnsFailure()
    {
        var (org, _) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var membershipId = MembershipOf(org, agent).Id;
        org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);
        org.ClearDomainEvents();

        var result = org.ChangeRole(membershipId, Role.Reporter, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Membership.InvalidTransition");
        MembershipOf(org, agent).Role.Should().Be(Role.Agent); // sin mutación parcial
    }

    [Fact]
    public void Organization_ChangeRole_SameRole_IsIdempotentWithoutNewEvents()
    {
        var (org, founder) = CreateOrgWithFounder();
        var membershipId = MembershipOf(org, founder).Id;
        var eventsBefore = org.DomainEvents.Count;

        var result = org.ChangeRole(membershipId, Role.TenantAdmin, Clock);

        result.IsSuccess.Should().BeTrue();
        org.DomainEvents.Count.Should().Be(eventsBefore);
    }

    // ------------------------------------------------------------------ Invariante último admin (combinación resultante)

    [Fact]
    public void Organization_SetStatus_DeactivatingLastActiveAdmin_ReturnsFailure()
    {
        var (org, founder) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var founderMembershipId = MembershipOf(org, founder).Id;

        var result = org.SetStatus(founderMembershipId, MembershipStatus.Deactivated, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.LastActiveAdmin");
        MembershipOf(org, founder).Status.Should().Be(MembershipStatus.Active); // sin mutación parcial
    }

    [Fact]
    public void Organization_SetStatus_DeactivatingAdminWithAnotherActiveAdmin_Succeeds()
    {
        var (org, founder) = CreateOrgWithFounder();
        var secondAdmin = UserId.From(Guid.NewGuid());
        org.AddMembership(secondAdmin, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var founderMembershipId = MembershipOf(org, founder).Id;

        var result = org.SetStatus(founderMembershipId, MembershipStatus.Deactivated, Clock);

        result.IsSuccess.Should().BeTrue(); // queda el segundo admin activo
        MembershipOf(org, founder).Status.Should().Be(MembershipStatus.Deactivated);
    }

    [Fact]
    public void Organization_ChangeRole_DegradingLastActiveAdmin_ReturnsFailure()
    {
        var (org, founder) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var founderMembershipId = MembershipOf(org, founder).Id;

        var result = org.ChangeRole(founderMembershipId, Role.Agent, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.LastActiveAdmin");
        MembershipOf(org, founder).Role.Should().Be(Role.TenantAdmin); // sin mutación parcial
    }

    [Fact]
    public void Organization_ChangeRole_DegradingAdminWithAnotherActiveAdmin_Succeeds()
    {
        var (org, founder) = CreateOrgWithFounder();
        var secondAdmin = UserId.From(Guid.NewGuid());
        org.AddMembership(secondAdmin, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var founderMembershipId = MembershipOf(org, founder).Id;

        var result = org.ChangeRole(founderMembershipId, Role.Reporter, Clock);

        result.IsSuccess.Should().BeTrue();
        MembershipOf(org, founder).Role.Should().Be(Role.Reporter);
    }

    /// <summary>
    /// El caso clave de H11: rol y estado en una única mutación. Degradar Y desactivar al último
    /// admin falla como conjunto, aunque aplicado campo a campo (primero el rol) pasaría.
    /// </summary>
    [Fact]
    public void Organization_ApplyMemberChanges_CombinedDegradeAndDeactivateLastAdmin_FailsAtomically()
    {
        var (org, founder) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var founderMembershipId = MembershipOf(org, founder).Id;
        var eventsBefore = org.DomainEvents.Count;

        var result = org.ApplyMemberChanges(founderMembershipId, Role.Agent, MembershipStatus.Deactivated, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.LastActiveAdmin");
        var founderMembership = MembershipOf(org, founder);
        founderMembership.Role.Should().Be(Role.TenantAdmin);  // estado intacto
        founderMembership.Status.Should().Be(MembershipStatus.Active);
        org.DomainEvents.Count.Should().Be(eventsBefore);      // sin eventos ni mutaciones parciales
    }

    [Fact]
    public void Organization_ApplyMemberChanges_CombinedDegradeAndDeactivateWithAnotherAdmin_Succeeds()
    {
        var (org, founder) = CreateOrgWithFounder();
        var secondAdmin = UserId.From(Guid.NewGuid());
        org.AddMembership(secondAdmin, Role.TenantAdmin, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var founderMembershipId = MembershipOf(org, founder).Id;
        org.ClearDomainEvents();

        var result = org.ApplyMemberChanges(founderMembershipId, Role.Agent, MembershipStatus.Deactivated, Clock);

        result.IsSuccess.Should().BeTrue();
        var founderMembership = MembershipOf(org, founder);
        founderMembership.Role.Should().Be(Role.Agent);
        founderMembership.Status.Should().Be(MembershipStatus.Deactivated);
        org.DomainEvents.OfType<MemberRoleChanged>().Should().ContainSingle();
        org.DomainEvents.OfType<MemberDeactivated>().Should().ContainSingle();
    }

    [Fact]
    public void Organization_ApplyMemberChanges_ActivateAndPromoteDeactivatedMember_Succeeds()
    {
        var (org, founder) = CreateOrgWithFounder();
        var reactivated = UserId.From(Guid.NewGuid());
        org.AddMembership(reactivated, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var membershipId = MembershipOf(org, reactivated).Id;
        org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);
        org.ClearDomainEvents();

        var result = org.ApplyMemberChanges(membershipId, Role.TenantAdmin, MembershipStatus.Active, Clock);

        result.IsSuccess.Should().BeTrue(); // la operación AÑADE un admin activo: el invariante lo permite
        var membership = MembershipOf(org, reactivated);
        membership.Role.Should().Be(Role.TenantAdmin);
        membership.Status.Should().Be(MembershipStatus.Active);
        org.DomainEvents.OfType<MemberActivated>().Should().ContainSingle();
        org.DomainEvents.OfType<MemberRoleChanged>().Should().ContainSingle();
    }

    [Fact]
    public void Organization_ApplyMemberChanges_DeactivatingPlainAgent_DoesNotTriggerInvariant()
    {
        var (org, founder) = CreateOrgWithFounder();
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, Clock);
        var agentMembershipId = MembershipOf(org, agent).Id;

        var result = org.ApplyMemberChanges(agentMembershipId, null, MembershipStatus.Deactivated, Clock);

        result.IsSuccess.Should().BeTrue(); // el admin activo sigue: no hay invariante que lo impida
    }

    // ------------------------------------------------------------------ CompleteFirstPasswordChange

    [Fact]
    public void Organization_CompleteFirstPasswordChange_OnInvitedMember_ActivatesClearsFlagAndEmitsEvent()
    {
        var (org, _) = CreateOrgWithFounder();
        var invited = UserId.From(Guid.NewGuid());
        org.AddMembership(invited, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, Clock);
        var membershipId = MembershipOf(org, invited).Id;
        org.ClearDomainEvents();

        var result = org.CompleteFirstPasswordChange(membershipId, Clock);

        result.IsSuccess.Should().BeTrue();
        var membership = MembershipOf(org, invited);
        membership.PasswordChangeRequired.Should().BeFalse();
        membership.Status.Should().Be(MembershipStatus.Active); // Invited → Active con el primer cambio (US-6)
        membership.ActivatedAt.Should().Be(FixedNow);

        var firstPasswordChanged = org.DomainEvents.OfType<FirstPasswordChanged>().Should().ContainSingle().Subject;
        firstPasswordChanged.MembershipId.Should().Be(membershipId);
        firstPasswordChanged.UserId.Should().Be(invited);
    }

    [Fact]
    public void Organization_CompleteFirstPasswordChange_WithoutRequirement_ReturnsFailure()
    {
        var (org, founder) = CreateOrgWithFounder();
        var membershipId = MembershipOf(org, founder).Id;

        var result = org.CompleteFirstPasswordChange(membershipId, Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Membership.PasswordChangeNotRequired");
        MembershipOf(org, founder).PasswordChangeRequired.Should().BeFalse(); // ya estaba limpio
    }

    [Fact]
    public void Organization_CompleteFirstPasswordChange_UnknownMembership_ReturnsFailure()
    {
        var (org, _) = CreateOrgWithFounder();

        var result = org.CompleteFirstPasswordChange(MembershipId.From(Guid.NewGuid()), Clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.MembershipNotFound");
    }
}
