using Fixedfy.Domain.Identity.ValueObjects;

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
/// <para>
/// <b>Spec 004 (H-04)</b>: <see cref="TwoFactorRequired"/> alimenta el gate de 2FA de Api (D1).
/// Los resolvers que proyectan este snapshot de forma posicional (7 parámetros) SIGUEN
/// compilando: el parámetro es opcional con default <c>false</c> (fail-closed). El cálculo
/// canónico vive en <see cref="TwoFactorGateEvaluator"/> y se aplica con
/// <see cref="ApplyTwoFactorGate"/> tras el lookup — proyección exigida en AMBOS resolvers
/// (<c>EfMembershipPermissionsResolver</c> y <c>DefaultMembershipResolver</c>): entrega
/// documentada a BE-03 (requiere join a <c>Users.TwoFactorEnabled</c>).
/// </para>
/// </remarks>
public sealed record MembershipSnapshot(
    Guid MembershipId,
    Guid OrganizationId,
    string OrganizationSlug,
    string Role,
    string Status,
    bool PasswordChangeRequired,
    bool OrganizationIsActive,
    bool TwoFactorRequired = false)
{
    /// <summary>
    /// Constructor de COMPATIBILIDAD (H-04): los resolvers de Infrastructure proyectan el
    /// snapshot DENTRO de árboles de expresión EF (<c>Select</c>), donde no se admiten argumentos
    /// opcionales (CS0854). Este ctor de 7 parámetros deja intactas las proyecciones existentes
    /// (default fail-closed <c>TwoFactorRequired=false</c>); la proyección real del flag es
    /// entrega de BE-03 vía <see cref="ApplyTwoFactorGate"/>.
    /// </summary>
    public MembershipSnapshot(
        Guid membershipId,
        Guid organizationId,
        string organizationSlug,
        string role,
        string status,
        bool passwordChangeRequired,
        bool organizationIsActive)
        : this(membershipId, organizationId, organizationSlug, role, status, passwordChangeRequired, organizationIsActive, TwoFactorRequired: false)
    {
    }
    /// <summary>
    /// H-04: proyecta el flag del gate sobre este snapshot con el estado 2FA del usuario leído
    /// de BD y el flag de entorno (D8). El snapshot NO lleva el flag del usuario: es el resolver
    /// (BE-03) quien lo trae del join; Application aporta la regla única.
    /// </summary>
    public MembershipSnapshot ApplyTwoFactorGate(bool userTwoFactorEnabled, bool enforceForTenantAdmin) =>
        this with
        {
            TwoFactorRequired = TwoFactorGateEvaluator.Evaluate(
                Role, Status, OrganizationIsActive, userTwoFactorEnabled, enforceForTenantAdmin)
        };
}

/// <summary>
/// Regla canónica del gate de 2FA (spec 004, D1/H-04): <c>TenantAdmin</c> activo en organización
/// activa, sin 2FA habilitado, SOLO si el flag de entorno (D8) está activo. Fuente única en
/// Application: los resolvers de Infrastructure (BE-03) delegan aquí (mismo patrón que
/// <see cref="PermissionPolicy.Evaluate"/>). H-11: el flag afecta SOLO a este cálculo, jamás a la
/// regla de dominio <c>User.TwoFactorMandatory</c>; con flag <c>false</c> el resultado es SIEMPRE
/// <c>false</c> (test exigido).
/// </summary>
public static class TwoFactorGateEvaluator
{
    public static bool Evaluate(
        string role,
        string status,
        bool organizationIsActive,
        bool userTwoFactorEnabled,
        bool enforceForTenantAdmin) =>
        enforceForTenantAdmin
        && organizationIsActive
        && string.Equals(status, MembershipStatus.Active.Value, StringComparison.Ordinal)
        && string.Equals(role, Role.TenantAdmin.Value, StringComparison.Ordinal)
        && !userTwoFactorEnabled;
}
