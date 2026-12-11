using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Autoridad de autorización por BD (spec 003, D5/§2): el permiso se resuelve POR PETICIÓN desde
/// la membership activa (rol + estado + organización activa), nunca desde claims del token —
/// desactivar a un usuario o cambiar su rol corta el acceso de inmediato (US-4) sin esperar a que
/// expire el access token de 15 minutos.
/// </summary>
/// <remarks>
/// <para>
/// El catálogo de permisos y el mapa Rol→Permisos viven EN APPLICATION
/// (<see cref="Permissions"/>/<see cref="RolePermissions"/>); la lógica canónica de decisión es
/// <see cref="PermissionPolicy.Evaluate"/>. La implementación de Infrastructure (T4) DEBE
/// delegar en <see cref="PermissionPolicy"/> con el snapshot que cargue: así la decisión es
/// testeable en Application y la infraestructura solo hace el lookup.
/// </para>
/// <para>
/// <paramref name="tenantId"/> SIEMPRE deriva del JWT autenticado (nunca de un valor del
/// cliente): el snapshot solo es válido si la membership del usuario pertenece a esa
/// organización — verificación de pertenencia recurso-tenant (AGENTS §3/§15).
/// </para>
/// </remarks>
public interface IMembershipPermissionsResolver
{
    /// <summary>
    /// Snapshot único por petición (H12): <see langword="null"/> si el usuario no tiene
    /// membership <c>Active</c> en la organización del tenant (incluye ids ajenos y
    /// desactivados: "sin permiso", sin filtrar existencias).
    /// </summary>
    Task<MembershipSnapshot?> ResolveSnapshotAsync(
        UserId userId,
        Guid tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// ¿Tiene el usuario el permiso indicado en el tenant? Delega en
    /// <see cref="PermissionPolicy.Evaluate"/> (rol <c>Active</c> + organización activa + catálogo).
    /// </summary>
    Task<bool> HasPermissionAsync(
        UserId userId,
        Guid tenantId,
        string permission,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Política canónica de permisos sobre un <see cref="MembershipSnapshot"/> (fuente única en
/// Application; la implementación de Infrastructure delega aquí). Reglas (spec §2):
/// membership <c>Active</c> + organización activa + el rol del snapshot otorga el permiso según
/// el catálogo. Un permiso desconocido se deniega por defecto (fail-closed).
/// </summary>
public static class PermissionPolicy
{
    /// <summary>Evalúa el permiso sobre el snapshot (o <see langword="null"/> ⇒ denegado).</summary>
    public static bool Evaluate(MembershipSnapshot? snapshot, string permission) =>
        snapshot is not null
        && snapshot.OrganizationIsActive
        && string.Equals(snapshot.Status, MembershipStatus.Active.Value, StringComparison.Ordinal)
        && RolePermissions.Grants(snapshot.Role, permission);
}
