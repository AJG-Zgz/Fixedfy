using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

/// <summary>
/// Tests de <c>Membership.DeactivatedAt</c> (spec 004, §3/US-6/US-8, H-08): se fija DENTRO de
/// <c>Membership.Deactivate(clock)</c> vía la raíz <c>Organization</c>; decisión de BE-01
/// documentada — al REACTIVAR vuelve a <c>null</c> (una membership Active ya no está
/// desactivada; el histórico vive en AuditLog) y una re-desactivación fija el NUEVO instante.
/// </summary>
public class MembershipDeactivatedAtTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TestClock Clock = new(FixedNow);

    private static (Organization Org, MembershipId MembershipId) CreateOrgWithAgent(TestClock clock)
    {
        var founder = UserId.From(Guid.NewGuid());
        var org = Organization.Provision("Acme Soporte", "acme", founder, clock).Value;
        var agent = UserId.From(Guid.NewGuid());
        org.AddMembership(agent, Role.Agent, MembershipStatus.Active, passwordChangeRequired: false, clock);
        var membershipId = org.Memberships.Single(membership => membership.UserId.Equals(agent)).Id;
        return (org, membershipId);
    }

    private static Membership MembershipOf(Organization org, MembershipId membershipId) =>
        org.Memberships.Single(membership => membership.Id.Equals(membershipId));

    [Fact]
    public void Organization_SetStatus_Deactivate_SetsDeactivatedAt()
    {
        var (org, membershipId) = CreateOrgWithAgent(Clock);

        var result = org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);

        result.IsSuccess.Should().BeTrue();
        var membership = MembershipOf(org, membershipId);
        membership.Status.Should().Be(MembershipStatus.Deactivated);
        membership.DeactivatedAt.Should().Be(Clock.UtcNow); // H-08: fijado dentro de Deactivate(clock)
    }

    /// <summary>DECISIÓN de BE-01 (documentada en el comentario de la propiedad): al reactivar,
    /// <c>DeactivatedAt</c> vuelve a <c>null</c> — la membership ya no está desactivada, el export
    /// (US-6, campo <c>deactivatedAt</c>) no debe mostrar una desactivación inexistente y el
    /// histórico queda en AuditLog. Coherente con ActivatedAt (que sí se conserva por ser el
    /// primer alta, semántica distinta).</summary>
    [Fact]
    public void Organization_SetStatus_Reactivate_ClearsDeactivatedAt()
    {
        var (org, membershipId) = CreateOrgWithAgent(Clock);
        org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);
        var laterClock = new TestClock(FixedNow.AddDays(7));

        var result = org.SetStatus(membershipId, MembershipStatus.Active, laterClock);

        result.IsSuccess.Should().BeTrue();
        var membership = MembershipOf(org, membershipId);
        membership.Status.Should().Be(MembershipStatus.Active);
        membership.DeactivatedAt.Should().BeNull(); // decisión: no queda instante histórico stale
        membership.ActivatedAt.Should().Be(FixedNow); // el primer alta NO se toca (semántica 003)
    }

    /// <summary>Tras reactivar y re-desactivar, el reloj de retención reinicia con el NUEVO
    /// instante (nunca el de la desactivación anterior).</summary>
    [Fact]
    public void Organization_SetStatus_RedactivateAndDeactivateAgain_SetsNewDeactivatedAt()
    {
        var (org, membershipId) = CreateOrgWithAgent(Clock);
        org.SetStatus(membershipId, MembershipStatus.Deactivated, Clock);
        var reactivationClock = new TestClock(FixedNow.AddDays(7));
        org.SetStatus(membershipId, MembershipStatus.Active, reactivationClock);
        var secondDeactivationClock = new TestClock(FixedNow.AddDays(14));

        var result = org.SetStatus(membershipId, MembershipStatus.Deactivated, secondDeactivationClock);

        result.IsSuccess.Should().BeTrue();
        MembershipOf(org, membershipId).DeactivatedAt.Should().Be(secondDeactivationClock.UtcNow);
    }

    [Fact]
    public void Membership_Invited_NeverHasDeactivatedAt()
    {
        var (org, _) = CreateOrgWithAgent(Clock);
        var invited = UserId.From(Guid.NewGuid());
        org.AddMembership(invited, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, Clock);
        var membershipId = org.Memberships.Single(membership => membership.UserId.Equals(invited)).Id;

        var membership = MembershipOf(org, membershipId);
        membership.Status.Should().Be(MembershipStatus.Invited);
        membership.DeactivatedAt.Should().BeNull(); // nace null y no se fija hasta una desactivación real
    }

    /// <summary>La activación por primer cambio de contraseña (Invited → Active) tampoco toca
    /// DeactivatedAt: nunca hubo desactivación previa.</summary>
    [Fact]
    public void Organization_CompleteFirstPasswordChange_LeavesDeactivatedAtNull()
    {
        var (org, _) = CreateOrgWithAgent(Clock);
        var invited = UserId.From(Guid.NewGuid());
        org.AddMembership(invited, Role.Agent, MembershipStatus.Invited, passwordChangeRequired: true, Clock);
        var membershipId = org.Memberships.Single(membership => membership.UserId.Equals(invited)).Id;

        var result = org.CompleteFirstPasswordChange(membershipId, Clock);

        result.IsSuccess.Should().BeTrue();
        MembershipOf(org, membershipId).DeactivatedAt.Should().BeNull();
    }
}
