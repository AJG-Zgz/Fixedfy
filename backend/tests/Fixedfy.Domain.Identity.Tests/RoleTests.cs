using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Domain.Identity.Tests;

public class RoleTests
{
    [Theory]
    [InlineData("TenantAdmin")]
    [InlineData("Agent")]
    [InlineData("Reporter")]
    public void Role_Create_ValidName_ReturnsSingletonInstance(string roleName)
    {
        var result = Role.Create(roleName);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(roleName);
    }

    [Fact]
    public void Role_Create_ValidName_ReturnsCanonicalInstance()
    {
        Role.Create("TenantAdmin").Value.Should().BeSameAs(Role.TenantAdmin);
        Role.Create("Agent").Value.Should().BeSameAs(Role.Agent);
        Role.Create("Reporter").Value.Should().BeSameAs(Role.Reporter);
    }

    [Theory]
    [InlineData("tenantadmin")] // sensible a mayúsculas: sin normalizaciones
    [InlineData("ADMIN")]
    [InlineData("Owner")]
    [InlineData("Manager")]
    [InlineData("")]
    public void Role_Create_UnknownName_ReturnsFailure(string unknown)
    {
        var result = Role.Create(unknown);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().BeOneOf("Role.Unknown", "Role.Empty");
    }

    [Fact]
    public void Role_IsTenantAdmin_DistinguishesAdminFromOtherRoles()
    {
        Role.TenantAdmin.IsTenantAdmin.Should().BeTrue();
        Role.Agent.IsTenantAdmin.Should().BeFalse();
        Role.Reporter.IsTenantAdmin.Should().BeFalse();
    }

    [Fact]
    public void Role_Equality_SameName_AreEqual()
    {
        var agent = Role.Create("Agent").Value;

        agent.Should().Be(Role.Agent);
        agent.Should().NotBe(Role.TenantAdmin);
    }
}

public class MembershipStatusTests
{
    [Theory]
    [InlineData("Invited")]
    [InlineData("Active")]
    [InlineData("Deactivated")]
    public void MembershipStatus_Create_ValidName_ReturnsSingletonInstance(string statusName)
    {
        var result = MembershipStatus.Create(statusName);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(statusName);
    }

    [Fact]
    public void MembershipStatus_Create_ValidName_ReturnsCanonicalInstance()
    {
        MembershipStatus.Create("Invited").Value.Should().BeSameAs(MembershipStatus.Invited);
        MembershipStatus.Create("Active").Value.Should().BeSameAs(MembershipStatus.Active);
        MembershipStatus.Create("Deactivated").Value.Should().BeSameAs(MembershipStatus.Deactivated);
    }

    [Theory]
    [InlineData("active")]       // sensible a mayúsculas
    [InlineData("Inactive")]
    [InlineData("Suspended")]
    [InlineData("")]
    public void MembershipStatus_Create_UnknownName_ReturnsFailure(string unknown)
    {
        var result = MembershipStatus.Create(unknown);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().BeOneOf("MembershipStatus.Unknown", "MembershipStatus.Empty");
    }

    [Fact]
    public void MembershipStatus_Equality_SameName_AreEqual()
    {
        var active = MembershipStatus.Create("Active").Value;

        active.Should().Be(MembershipStatus.Active);
        active.Should().NotBe(MembershipStatus.Deactivated);
    }
}
