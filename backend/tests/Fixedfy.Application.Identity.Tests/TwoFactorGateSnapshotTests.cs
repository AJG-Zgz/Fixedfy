using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>H-04/H-11 (spec 004): el cálculo canónico del flag del gate y el snapshot con default.</summary>
public class TwoFactorGateSnapshotTests
{
    [Fact]
    public void Snapshot_PositionalSevenArgs_TwoFactorRequiredDefaultsFalse()
    {
        // Compatibilidad H-04: las proyecciones posicionales de 7 parámetros (003) siguen válidas.
        var snapshot = TestMemberships.Active(Guid.NewGuid());

        snapshot.TwoFactorRequired.Should().BeFalse();
    }

    [Fact]
    public void Evaluator_AdminActiveWithoutTwoFactor_FlagOn_IsRequired()
    {
        TwoFactorGateEvaluator.Evaluate(
            role: "TenantAdmin", status: "Active", organizationIsActive: true,
            userTwoFactorEnabled: false, enforceForTenantAdmin: true)
            .Should().BeTrue();
    }

    [Fact]
    public void Evaluator_FlagOff_IsAlwaysFalse()
    {
        // H-11: el flag afecta SOLO al cálculo del snapshot, jamás a la regla TwoFactorMandatory.
        TwoFactorGateEvaluator.Evaluate(
            role: "TenantAdmin", status: "Active", organizationIsActive: true,
            userTwoFactorEnabled: false, enforceForTenantAdmin: false)
            .Should().BeFalse();
    }

    [Fact]
    public void Evaluator_NonAdminRole_OrInactiveMembership_IsNotRequired()
    {
        TwoFactorGateEvaluator.Evaluate(
            role: "Agent", status: "Active", organizationIsActive: true,
            userTwoFactorEnabled: false, enforceForTenantAdmin: true)
            .Should().BeFalse();

        TwoFactorGateEvaluator.Evaluate(
            role: "TenantAdmin", status: "Deactivated", organizationIsActive: true,
            userTwoFactorEnabled: false, enforceForTenantAdmin: true)
            .Should().BeFalse();

        TwoFactorGateEvaluator.Evaluate(
            role: "TenantAdmin", status: "Active", organizationIsActive: false,
            userTwoFactorEnabled: false, enforceForTenantAdmin: true)
            .Should().BeFalse();
    }

    [Fact]
    public void Evaluator_AdminWithTwoFactorEnabled_IsNotRequired()
    {
        TwoFactorGateEvaluator.Evaluate(
            role: "TenantAdmin", status: "Active", organizationIsActive: true,
            userTwoFactorEnabled: true, enforceForTenantAdmin: true)
            .Should().BeFalse();
    }

    [Fact]
    public void ApplyTwoFactorGate_ProjectsFlagOnSnapshot()
    {
        var admin = TestMemberships.Active(Guid.NewGuid(), role: "TenantAdmin");
        var agent = TestMemberships.Active(Guid.NewGuid(), role: "Agent");

        admin.ApplyTwoFactorGate(userTwoFactorEnabled: false, enforceForTenantAdmin: true)
            .TwoFactorRequired.Should().BeTrue();
        admin.ApplyTwoFactorGate(userTwoFactorEnabled: true, enforceForTenantAdmin: true)
            .TwoFactorRequired.Should().BeFalse();
        agent.ApplyTwoFactorGate(userTwoFactorEnabled: false, enforceForTenantAdmin: true)
            .TwoFactorRequired.Should().BeFalse();
        admin.ApplyTwoFactorGate(userTwoFactorEnabled: false, enforceForTenantAdmin: false)
            .TwoFactorRequired.Should().BeFalse();
    }
}
