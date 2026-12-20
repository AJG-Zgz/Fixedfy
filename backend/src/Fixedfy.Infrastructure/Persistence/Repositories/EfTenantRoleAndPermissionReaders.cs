using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lectura del ROL EFECTIVO del actor dentro del tenant (spec 007, US-1/D2; implementa el
/// puerto exacto <see cref="ITenantRoleReader"/>). <b>REUSA</b> el resolver de permisos de 003
/// (<see cref="IMembershipPermissionsResolver.ResolveSnapshotAsync"/>, ya registrado en la
/// composición) en lugar de duplicar la consulta de snapshot: la fuente de verdad de la
/// membership (joins Membership×Organization×User con el gate 2FA) es la de 003 (H12, sin
/// caché) y esta clase SOLO traduce el snapshot al valor canónico del rol.
/// </summary>
/// <remarks>
/// <para>
/// <b>Fail-closed (AGENTS §15, contrato del puerto)</b>: devuelve <see langword="null"/> —
/// "sin perfil de autorización confiable" — si no hay snapshot (id ajeno, membership inexistente),
/// si la organización está INACTIVA, si la membership no está <see cref="MembershipStatus.Active"/>
/// (incluida <c>Invited</c>/<c>Deactivated</c>) o si el rol del snapshot NO es uno de los
/// canónicos del catálogo de 003 (<see cref="Role.TenantAdmin"/>, <see cref="Role.Agent"/>,
/// <see cref="Role.Reporter"/>). El handler trata null como "sin perfil completo" → 403;
/// jamás se deriva autorización de un valor no confiable.
/// </para>
/// <para>
/// <b>Sin caché</b> (patrón de 003 H12, heredado del resolver): la lectura es por petición;
/// una desactivación o un cambio de rol corta el acceso de inmediato.
/// </para>
/// </remarks>
public sealed class EfTenantRoleReader(IMembershipPermissionsResolver resolver) : ITenantRoleReader
{
    public async Task<string?> GetEffectiveRoleAsync(Guid userId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        var snapshot = await resolver.ResolveSnapshotAsync(UserId.From(userId), organizationId, cancellationToken);

        if (snapshot is not { OrganizationIsActive: true }
            || !string.Equals(snapshot.Status, MembershipStatus.Active.Value, StringComparison.Ordinal))
        {
            return null;
        }

        // Solo valores canónicos del catálogo de 003 (el puerto DEBE emitir TenantRoles): un
        // rol fuera del catálogo (dato corrupto) ⇒ null (fail-closed).
        return snapshot.Role == Role.TenantAdmin.Value
            || snapshot.Role == Role.Agent.Value
            || snapshot.Role == Role.Reporter.Value
            ? snapshot.Role
            : null;
    }
}

/// <summary>
/// Lectura de PERMISOS del actor por petición (spec 007 US-2/US-3, D9; implementa el puerto
/// exacto <see cref="ITenantPermissionReader"/>). <b>REUSA</b> el resolver de permisos de 003
/// (<see cref="IMembershipPermissionsResolver.HasPermissionAsync"/>): la DECISIÓN canónica vive
/// en <see cref="Fixedfy.Application.Identity.Ports.PermissionPolicy"/> (catálogo + mapa
/// Rol→Permisos de <c>RolePermissions</c>, Application) y esta clase SOLO adapta la firma —
/// Infrastructure jamás duplica la matriz (fuente de verdad: catálogo de 003, ver doc del
/// puerto: las constantes <c>IncidentPermissions</c> de T2 coinciden con ese catálogo).
/// </summary>
/// <remarks>
/// <para>
/// Resuelve contra BD POR PETICIÓN (nunca desde claims del token — revocación inmediata, 003
/// D5): membership activa + organización activa + rol que otorga el permiso según el mapa
/// canónico. Un permiso desconocido o un actor sin membership activa ⇒ <see langword="false"/>
/// (fail-closed, semántica de <see cref="Fixedfy.Application.Identity.Ports.PermissionPolicy"/>).
/// </para>
/// <para>
/// El <paramref name="organizationId"/> SIEMPRE es el tenant autenticado (el Api lo deriva del
/// JWT): el resolver verifica la pertenencia recurso-tenant de la membership (AGENTS §15).
/// </para>
/// </remarks>
public sealed class EfTenantPermissionReader(IMembershipPermissionsResolver resolver) : ITenantPermissionReader
{
    public Task<bool> HasPermissionAsync(Guid userId, Guid organizationId, string permission, CancellationToken cancellationToken = default)
        => resolver.HasPermissionAsync(UserId.From(userId), organizationId, permission, cancellationToken);
}
