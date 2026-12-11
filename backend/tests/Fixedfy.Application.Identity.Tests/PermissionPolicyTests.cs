using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>
/// Catálogo RBAC de spec 003 §2 (matriz Rol→Permiso) y política canónica de decisión
/// (<see cref="PermissionPolicy"/>, fuente única que debe delegar la implementación de T4).
/// </summary>
public class PermissionPolicyTests
{
    private static readonly string[] AllPermissions =
    [
        Permissions.UserList,
        Permissions.UserInvite,
        Permissions.UserManage,
        Permissions.TenantConfigure,
        Permissions.IncidentCreate,
        Permissions.IncidentAssign,
        Permissions.IncidentTransition,
        Permissions.IncidentComment,
        Permissions.IncidentCommentInternal,
        Permissions.IncidentView,
        Permissions.ReportView,
    ];

    [Fact]
    public void Catalog_AllNames_AreColonPolicyFormat()
    {
        Permissions.All.Should().OnlyContain(permission => permission.Contains(':'));
        Permissions.All.Should().HaveCount(AllPermissions.Length);
        Permissions.IsKnown(Permissions.UserInvite).Should().BeTrue();
    }

    [Fact]
    public void RolePermissions_TenantAdmin_GrantsAllCatalogPermissions()
    {
        foreach (var permission in AllPermissions)
        {
            RolePermissions.Grants(Role.TenantAdmin.Value, permission)
                .Should().BeTrue($"TenantAdmin debe tener {permission}");
        }
    }

    [Fact]
    public void RolePermissions_Agent_GrantsIncidentOperationsAndReports()
    {
        RolePermissions.Grants(Role.Agent.Value, Permissions.IncidentCreate).Should().BeTrue();
        RolePermissions.Grants(Role.Agent.Value, Permissions.IncidentAssign).Should().BeTrue();
        RolePermissions.Grants(Role.Agent.Value, Permissions.IncidentTransition).Should().BeTrue();
        RolePermissions.Grants(Role.Agent.Value, Permissions.IncidentComment).Should().BeTrue();
        RolePermissions.Grants(Role.Agent.Value, Permissions.IncidentCommentInternal).Should().BeTrue();
        RolePermissions.Grants(Role.Agent.Value, Permissions.IncidentView).Should().BeTrue();
        RolePermissions.Grants(Role.Agent.Value, Permissions.ReportView).Should().BeTrue();
    }

    [Fact]
    public void RolePermissions_Agent_GrantsNoUserOrTenantAdministration()
    {
        foreach (var permission in new[]
                 {
                     Permissions.UserList, Permissions.UserInvite,
                     Permissions.UserManage, Permissions.TenantConfigure,
                 })
        {
            RolePermissions.Grants(Role.Agent.Value, permission)
                .Should().BeFalse($"Agent NO debe tener {permission}");
        }
    }

    [Fact]
    public void RolePermissions_Reporter_GrantsCreateViewCommentOnly()
    {
        RolePermissions.Grants(Role.Reporter.Value, Permissions.IncidentCreate).Should().BeTrue();
        RolePermissions.Grants(Role.Reporter.Value, Permissions.IncidentView).Should().BeTrue();
        RolePermissions.Grants(Role.Reporter.Value, Permissions.IncidentComment).Should().BeTrue();

        foreach (var permission in new[]
                 {
                     Permissions.IncidentAssign, Permissions.IncidentTransition,
                     Permissions.IncidentCommentInternal, Permissions.ReportView,
                     Permissions.UserList, Permissions.UserInvite, Permissions.UserManage,
                     Permissions.TenantConfigure,
                 })
        {
            RolePermissions.Grants(Role.Reporter.Value, permission)
                .Should().BeFalse($"Reporter NO debe tener {permission}");
        }
    }

    [Fact]
    public void RolePermissions_UnknownPermission_IsDeniedForEveryRole()
    {
        foreach (var role in new[] { Role.TenantAdmin.Value, Role.Agent.Value, Role.Reporter.Value })
        {
            RolePermissions.Grants(role, "Incident:Delete").Should().BeFalse();
            RolePermissions.Grants(role, string.Empty).Should().BeFalse();
        }

        RolePermissions.ForRole("SuperAdmin").Should().BeEmpty();
    }

    /// <summary>
    /// La política exige membership Active + organización activa: Invited/Deactivated u org
    /// inactiva ⇒ denegado. El gate del PRIMER cambio de contraseña NO es un permiso: lo decide
    /// el snapshot (<c>PasswordChangeRequired</c>) que Api evalúa como fallback policy (T5).
    /// </summary>
    [Fact]
    public void Policy_InactiveMembershipOrOrganization_IsDenied()
    {
        var tenant = Guid.NewGuid();

        var invited = new MembershipSnapshot(Guid.NewGuid(), tenant, "acme", Role.TenantAdmin.Value,
            "Invited", PasswordChangeRequired: true, OrganizationIsActive: true);
        PermissionPolicy.Evaluate(invited, Permissions.UserInvite).Should().BeFalse();

        var deactivated = new MembershipSnapshot(Guid.NewGuid(), tenant, "acme", Role.TenantAdmin.Value,
            "Deactivated", PasswordChangeRequired: false, OrganizationIsActive: true);
        PermissionPolicy.Evaluate(deactivated, Permissions.UserList).Should().BeFalse();

        var inactiveOrg = new MembershipSnapshot(Guid.NewGuid(), tenant, "acme", Role.TenantAdmin.Value,
            "Active", PasswordChangeRequired: false, OrganizationIsActive: false);
        PermissionPolicy.Evaluate(inactiveOrg, Permissions.UserList).Should().BeFalse();
    }

    [Fact]
    public void Policy_ActiveMembership_GrantsAccordingToRole()
    {
        var tenant = Guid.NewGuid();
        var admin = new MembershipSnapshot(Guid.NewGuid(), tenant, "acme", Role.TenantAdmin.Value,
            "Active", PasswordChangeRequired: false, OrganizationIsActive: true);

        PermissionPolicy.Evaluate(admin, Permissions.UserInvite).Should().BeTrue();
        PermissionPolicy.Evaluate(admin, "Incident:Delete").Should().BeFalse(); // fail-closed
        PermissionPolicy.Evaluate(null, Permissions.UserInvite).Should().BeFalse();
    }
}
