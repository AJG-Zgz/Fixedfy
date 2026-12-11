namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Snapshot único de la membership de un usuario (spec 003, H12): la fotografía por petición de
/// <c>{Role, Status, PasswordChangeRequired, OrganizationIsActive}</c> más los identificadores
/// (membership y organización) y el slug. Es la ÚNICA materia prima de la autorización (D5):
/// las políticas de permiso y el gate de primer cambio de contraseña la consumen sin volver a
/// tocar BD, y el claim <c>tenant_slug</c> se emite desde aquí en login/refresh.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sin caché por defecto</b> (H12/design): una caché rompería la garantía de revocación
/// inmediata ante <c>MemberDeactivated</c>/<c>MemberRoleChanged</c>; si algún día se introduce,
/// requiere decisión humana + test de invalidación.
/// </para>
/// <para>
/// <see cref="Status"/> y <see cref="Role"/> son los valores canónicos de los VOs de dominio
/// (<c>Active</c>/<c>Invited</c>/<c>Deactivated</c>; <c>TenantAdmin</c>/<c>Agent</c>/<c>Reporter</c>).
/// </para>
/// </remarks>
public sealed record MembershipSnapshot(
    Guid MembershipId,
    Guid OrganizationId,
    string OrganizationSlug,
    string Role,
    string Status,
    bool PasswordChangeRequired,
    bool OrganizationIsActive);
