using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Resolución de membership para login/refresh/primer cambio de contraseña (spec 003, D4):
/// devuelve la membership usable del usuario — <c>Active</c>, o <c>Invited</c> para el flujo del
/// primer cambio — de una organización activa, con el snapshot completo (H12). SUSTITUYE a la
/// resolución provisional por <c>User.TenantId</c> de 002 (F-02: ninguna lectura de
/// <c>User.TenantId</c> para derivar tenant/estado).
/// </summary>
/// <remarks>
/// <para>
/// <b>Ruta de plataforma exenta del filtro global (H1, design §2.9)</b>: se invoca ANTES de que
/// exista contexto de tenant autenticado (login, refresh, cambio de contraseña), de modo que el
/// filtro global enraizado en <c>CurrentTenantId</c> (nulo) devolvería 0 filas y bloquearía el
/// login legítimo. Este tipo está declarado como camino autorizado de plataforma y debe figurar
/// en la allowlist del escáner de <c>IgnoreQueryFilters</c> POR NOMBRE DE TIPO COMPLETO
/// (<c>Fixedfy.Infrastructure.Identity.DefaultMembershipResolver</c>), con el test que falla si
/// la allowlist pierde esta entrada (H1). No es un patrón imitable por código de feature.
/// </para>
/// <para>
/// La consulta solo cruza <c>Memberships</c> (UserId único global, una fila como mucho) con
/// <c>Organizations</c> (entidad tenant sin filtro) y <c>Users</c> (datos de identidad sin
/// filtro). Fail-closed: sin coincidencia Active/Invited+org activa ⇒ <see langword="null"/>
/// (login ⇒ <c>403 NoActiveMembership</c>).
/// </para>
/// <para>
/// <b>Spec 004 (H-04)</b>: el snapshot se proyecta con el estado 2FA del usuario (join a
/// <c>Users.TwoFactorEnabled</c> en la MISMA query — evita N+1) y el gate se aplica FUERA del
/// árbol de expresión, tras materializar, con <see cref="MembershipSnapshot.ApplyTwoFactorGate"/>
/// (regla canónica en <see cref="TwoFactorGateEvaluator"/>; flag de entorno por
/// <c>IOptions&lt;TwoFactorOptions&gt;</c>, D8/H-11: con flag <c>false</c> el resultado es
/// SIEMPRE <c>TwoFactorRequired=false</c>).
/// </para>
/// </remarks>
public sealed class DefaultMembershipResolver(
    FixedfyDbContext dbContext,
    IOptions<TwoFactorOptions> twoFactorOptions) : IMembershipResolver
{
    private readonly bool _enforceForTenantAdmin = twoFactorOptions.Value.EnforceForTenantAdmin;

    public async Task<MembershipSnapshot?> ResolveAsync(UserId userId, CancellationToken cancellationToken = default)
    {
        // IgnoreQueryFilters EXENTO y documentado (H1): ver remarks de la clase. Ruta de
        // plataforma pre-autenticación; jamás replicar en código de feature.
        var row = await dbContext.Memberships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(membership => membership.UserId == userId
                && ((string)membership.Status == MembershipStatus.Active.Value
                    || (string)membership.Status == MembershipStatus.Invited.Value))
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
            .Where(pair => pair.organization.IsActive)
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
}
