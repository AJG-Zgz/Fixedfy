using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Resolución de permisos por BD POR PETICIÓN (spec 003, D5/§2): el snapshot
/// <see cref="MembershipSnapshot"/> se lee de la membership del usuario en la organización del
/// tenant autenticado y la DECISIÓN canónica se delega en <see cref="PermissionPolicy"/>
/// (Application es la fuente única de la política; Infrastructure solo hace el lookup).
/// </summary>
/// <remarks>
/// <para>
/// La consulta respeta el filtro global de <c>Membership</c> (enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c>) y ADEMÁS filtra explícitamente por el tenant del
/// token (AGENTS §15: el filtro global no es la única defensa). A diferencia de
/// <c>DefaultMembershipResolver</c> NO es ruta de plataforma pre-autenticación: aquí ya existe
/// contexto de tenant autenticado, así que el filtro global actúa como segunda barrera y NO
/// hay <c>IgnoreQueryFilters</c>.
/// </para>
/// <para>
/// Sin caché por defecto (H12): una caché rompería la garantía de revocación inmediata ante
/// <c>MemberDeactivated</c>/<c>MemberRoleChanged</c>.
/// </para>
/// </remarks>
public sealed class EfMembershipPermissionsResolver(FixedfyDbContext dbContext) : IMembershipPermissionsResolver
{
    public async Task<MembershipSnapshot?> ResolveSnapshotAsync(
        UserId userId,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return await dbContext.Memberships
            .AsNoTracking()
            .Where(membership => membership.UserId == userId
                && (Guid)membership.OrganizationId == tenantId)
            .Join(
                dbContext.Organizations.AsNoTracking(),
                membership => membership.OrganizationId,
                organization => organization.Id,
                (membership, organization) => new { membership, organization })
            .Select(pair => new MembershipSnapshot(
                pair.membership.Id.Value,
                pair.organization.Id.Value,
                pair.organization.Slug.Value,
                pair.membership.Role.Value,
                pair.membership.Status.Value,
                pair.membership.PasswordChangeRequired,
                pair.organization.IsActive))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> HasPermissionAsync(
        UserId userId,
        Guid tenantId,
        string permission,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await ResolveSnapshotAsync(userId, tenantId, cancellationToken);

        // Política canónica EN Application (fail-closed ante rol/permiso desconocidos): la
        // implementación de Infrastructure nunca duplica la decisión.
        return PermissionPolicy.Evaluate(snapshot, permission);
    }
}
