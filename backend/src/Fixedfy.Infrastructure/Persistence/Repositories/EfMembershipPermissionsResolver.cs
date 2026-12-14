using Fixedfy.Application.Identity.Authorization;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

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
/// <para>
/// <b>Spec 004 (H-04)</b>: el snapshot se proyecta con el estado 2FA del usuario (join a
/// <c>Users.TwoFactorEnabled</c> en la MISMA query — evita N+1) y el gate se aplica
/// FUERA del árbol de expresión, tras materializar, con
/// <see cref="MembershipSnapshot.ApplyTwoFactorGate"/> (la regla canónica vive en
/// <see cref="TwoFactorGateEvaluator"/>; el flag de entorno llega por
/// <c>IOptions&lt;TwoFactorOptions&gt;</c>, D8/H-11). Dentro del árbol no se admiten métodos
/// arbitrarios ni argumentos opcionales (CS0854 documentado por BE-02).
/// </para>
/// </remarks>
public sealed class EfMembershipPermissionsResolver(
    FixedfyDbContext dbContext,
    IOptions<TwoFactorOptions> twoFactorOptions) : IMembershipPermissionsResolver
{
    private readonly bool _enforceForTenantAdmin = twoFactorOptions.Value.EnforceForTenantAdmin;

    public async Task<MembershipSnapshot?> ResolveSnapshotAsync(
        UserId userId,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var row = await dbContext.Memberships
            .AsNoTracking()
            .Where(membership => membership.UserId == userId
                && (Guid)membership.OrganizationId == tenantId)
            .Join(
                dbContext.Organizations.AsNoTracking(),
                membership => membership.OrganizationId,
                organization => organization.Id,
                (membership, organization) => new { membership, organization })
            .Join(
                dbContext.Users.AsNoTracking(),
                pair => pair.membership.UserId,
                user => user.Id,
                (pair, user) => new
                {
                    pair.membership,
                    pair.organization,
                    user.TwoFactorEnabled,
                })
            // Solo escalares en la proyección (traducible por EF); el gate se aplica tras
            // materializar (H-04, fuera del árbol de expresión).
            .Select(pair => new
            {
                MembershipId = pair.membership.Id.Value,
                OrganizationId = pair.organization.Id.Value,
                OrganizationSlug = pair.organization.Slug.Value,
                Role = pair.membership.Role.Value,
                Status = pair.membership.Status.Value,
                pair.membership.PasswordChangeRequired,
                pair.organization.IsActive,
                pair.TwoFactorEnabled,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return null;
        }

        return new MembershipSnapshot(
            row.MembershipId,
            row.OrganizationId,
            row.OrganizationSlug,
            row.Role,
            row.Status,
            row.PasswordChangeRequired,
            row.IsActive)
            .ApplyTwoFactorGate(row.TwoFactorEnabled, _enforceForTenantAdmin);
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
