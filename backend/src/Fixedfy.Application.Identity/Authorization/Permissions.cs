namespace Fixedfy.Application.Identity.Authorization;

/// <summary>
/// Catálogo de permisos del contexto Identity &amp; Tenancy (spec 003, §2). Las políticas de Api
/// (T5) se registran con EXACTAMENTE estos nombres (`[Authorize(Policy="User:Invite")]`); nunca
/// se autoriza por string de rol. Un permiso fuera del catálogo se deniega siempre
/// (<see cref="Fixedfy.Application.Identity.Ports.PermissionPolicy"/>).
/// </summary>
public static class Permissions
{
    public const string UserList = "User:List";
    public const string UserInvite = "User:Invite";
    public const string UserManage = "User:Manage";
    public const string TenantConfigure = "Tenant:Configure";

    public const string IncidentCreate = "Incident:Create";
    public const string IncidentAssign = "Incident:Assign";
    public const string IncidentTransition = "Incident:Transition";
    public const string IncidentComment = "Incident:Comment";
    public const string IncidentCommentInternal = "Incident:CommentInternal";
    public const string IncidentView = "Incident:View";

    public const string ReportView = "Report:View";

    /// <summary>Catálogo completo (sin duplicados); base del fail-closed ante nombres desconocidos.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        UserList,
        UserInvite,
        UserManage,
        TenantConfigure,
        IncidentCreate,
        IncidentAssign,
        IncidentTransition,
        IncidentComment,
        IncidentCommentInternal,
        IncidentView,
        ReportView,
    ];

    /// <summary><see langword="true"/> si el nombre pertenece al catálogo (comparación exacta).</summary>
    public static bool IsKnown(string permission) =>
        All.Contains(permission, StringComparer.Ordinal);
}

/// <summary>
/// Mapa Rol→Permisos (spec 003, §2): la asignación de rol en la <c>Membership</c> otorga los
/// permisos del catálogo; la decisión por petición la evalúa
/// <see cref="Fixedfy.Application.Identity.Ports.PermissionPolicy"/> sobre el snapshot.
/// </summary>
public static class RolePermissions
{
    private static readonly Dictionary<string, IReadOnlySet<string>> Map = new(StringComparer.Ordinal)
    {
        // TenantAdmin: todos los permisos del catálogo.
        [Fixedfy.Domain.Identity.ValueObjects.Role.TenantAdmin.Value] = new HashSet<string>(
            Permissions.All, StringComparer.Ordinal),

        // Agent: todo Incident:* (CommentInternal incluido) + Report:View.
        [Fixedfy.Domain.Identity.ValueObjects.Role.Agent.Value] = new HashSet<string>(
        [
            Permissions.IncidentCreate,
            Permissions.IncidentAssign,
            Permissions.IncidentTransition,
            Permissions.IncidentComment,
            Permissions.IncidentCommentInternal,
            Permissions.IncidentView,
            Permissions.ReportView,
        ], StringComparer.Ordinal),

        // Reporter: Create/View/Comment de Incident; sin Report:View.
        [Fixedfy.Domain.Identity.ValueObjects.Role.Reporter.Value] = new HashSet<string>(
        [
            Permissions.IncidentCreate,
            Permissions.IncidentView,
            Permissions.IncidentComment,
        ], StringComparer.Ordinal),
    };

    /// <summary>
    /// <see langword="true"/> si el rol otorga el permiso. Rol o permiso desconocidos ⇒
    /// <see langword="false"/> (fail-closed; comparación exacta, VOs sensibles a mayúsculas).
    /// </summary>
    public static bool Grants(string role, string permission) =>
        Permissions.IsKnown(permission)
        && Map.TryGetValue(role, out var granted)
        && granted.Contains(permission);

    /// <summary>Permisos del rol (vacío si el rol es desconocido). Para diagnóstico/tests.</summary>
    public static IReadOnlyCollection<string> ForRole(string role) =>
        Map.TryGetValue(role, out var granted) ? granted : [];
}
