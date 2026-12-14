using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lecturas de plataforma para el job de retención y los flujos RGPD self-service (spec 004,
/// US-6/US-7/US-8, H-07/H-08/H-09/H-10). Implementación de <see cref="IRetentionCandidateStore"/>
/// con EF Core; Application jamás ve el <c>DbContext</c> (AGENTS §2).
/// </summary>
/// <remarks>
/// <para>
/// <b>IgnoreQueryFilters EXENTO (H1/H-10) — camino autorizado de plataforma</b>: los tres métodos
/// necesitan ver TODAS las memberships de un usuario —incluidas las de organizaciones distintas
/// a la del token o de un usuario ya desactivado—, que el filtro global (enraizado en
/// <c>CurrentTenantId</c>) oculta: el job corre sin contexto de tenant autenticado y
/// <c>DELETE /me</c> debe desactivar memberships de TODAS las organizaciones del titular
/// (H-07). Las exenciones por método llevan su comentario justificativo y el FQN de ESTA clase
/// debe estar en la allowlist del escáner de <c>IgnoreQueryFilters</c> con test guardián (patrón
/// de <c>DefaultMembershipResolver</c>, spec 003). No es un patrón imitable por código de
/// feature. Application jamás invoca este puerto con un id de usuario distinto del propio actor
/// (self-service) o de un candidato del job (sistema).
/// </para>
/// <para>
/// S-03: <see cref="GetMembershipStatesAsync"/> es la re-lectura FRESCA del handler dentro de la
/// transacción; el criterio fino de candidatos lo evalúa Application (el almacén solo aporta
/// candidatos + estados + organizaciones sin filtro para las mutaciones vía raíz).
/// </para>
/// </remarks>
public sealed class RetentionCandidateStore(FixedfyDbContext dbContext) : IRetentionCandidateStore
{
    public async Task<IReadOnlyList<RetentionCandidate>> GetCandidatesAsync(
        DateTimeOffset deactivatedOnOrBeforeUtc,
        CancellationToken cancellationToken = default)
    {
        // IgnoreQueryFilters EXENTO y documentado (H1/H-10): ver remarks de la clase.
        // Criterio «≥1 membership y TODAS desactivadas ≥ cutoff» (grueso; la re-validación
        // S-03 fina la hace el handler), sin GroupBy ni subconsulta correlacionada ni
        // comparación de DateTimeOffset en SQL (SQLite no traduce ninguno de los tres, AGENTS
        // §4 agnóstico): en SQL solo se compara el ESTADO (traducible en ambos motores) y el
        // umbral temporal se evalúa en memoria sobre las filas ya acotadas.
        var deactivatedRows = await dbContext.Memberships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(membership => (string)membership.Status == MembershipStatus.Deactivated.Value)
            .Select(membership => new { UserId = membership.UserId, membership.DeactivatedAt })
            .ToListAsync(cancellationToken);

        if (deactivatedRows.Count == 0)
        {
            return [];
        }

        // Usuarios con ALGUNA membership NO desactivada: quedan excluidos siempre (una
        // membership activa/invitada impide el criterio de «TODAS»).
        var violatingUserIds = await dbContext.Memberships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(membership => (string)membership.Status != MembershipStatus.Deactivated.Value)
            .Select(membership => membership.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var violatingIdSet = violatingUserIds.ToHashSet();

        // Umbral temporal EN MEMORIA: TODAS las memberships del usuario (las filas traen solo
        // las desactivadas; los violadores ya se excluyen aparte) dentro del umbral.
        var userIds = deactivatedRows
            .GroupBy(row => row.UserId)
            .Where(group => !violatingIdSet.Contains(group.Key)
                && group.All(row => row.DeactivatedAt != null && row.DeactivatedAt <= deactivatedOnOrBeforeUtc))
            .Select(group => group.Key)
            .ToList();

        // Consulta 2 — usuarios de esos ids que siguen inactivos y NO anonimizados
        // (idempotencia + criterio del plan §10). <c>User</c> no lleva filtro global.
        var candidates = await dbContext.Users
            .AsNoTracking()
            .Where(user => userIds.Contains(user.Id) && !user.IsActive && !user.IsAnonymized)
            .Select(user => new RetentionCandidate(user.Id.Value))
            .ToListAsync(cancellationToken);

        return candidates;
    }

    public async Task<IReadOnlyList<UserMembershipState>> GetMembershipStatesAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var userIdEntity = UserId.From(userId);

        // IgnoreQueryFilters EXENTO y documentado (H1): ver remarks de la clase. S-03 (lectura
        // fresca en la transacción) y descubrimiento de organizaciones para DELETE /me. Sin
        // ORDER BY: el contrato del puerto no lo exige (el handler S-03 re-valida el conjunto
        // completo) y un orden por DateTimeOffset no es traducible en todos los proveedores
        // (agnóstico de motor, AGENTS §4).
        var states = await dbContext.Memberships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(membership => membership.UserId == userIdEntity)
            .Join(
                dbContext.Organizations.AsNoTracking(),
                membership => membership.OrganizationId,
                organization => organization.Id,
                (membership, organization) => new UserMembershipState(
                    membership.Id.Value,
                    organization.Id.Value,
                    organization.Name,
                    membership.Role.Value,
                    membership.Status.Value,
                    organization.IsActive,
                    membership.CreatedAt,
                    membership.ActivatedAt,
                    membership.DeactivatedAt))
            .ToListAsync(cancellationToken);

        return states;
    }

    public async Task<Organization?> GetOrganizationForSystemMutationsAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default)
    {
        // IgnoreQueryFilters EXENTO y documentado (H1): ver remarks de la clase. La raíz se carga
        // TRACKED (mutable) CON TODAS sus memberships para que el handler desactive vía la raíz
        // (H-08: hijas solo vía raíz; el invariante de último admin evalúa el conjunto completo).
        // Sin Include selectivo: el invariante necesita ver TODAS las memberships de la org.
        var organization = await dbContext.Organizations
            .IgnoreQueryFilters()
            .Include(organization => organization.Memberships)
            .FirstOrDefaultAsync(organization => organization.Id == organizationId, cancellationToken);

        return organization;
    }
}
