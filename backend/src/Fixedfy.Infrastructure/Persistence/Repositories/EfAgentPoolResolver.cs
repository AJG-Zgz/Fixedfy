using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Resolvedor del pool de asignación (spec 007, D3/US-2; implementa el puerto exacto
/// <see cref="IAgentPoolResolver"/>): proyecta las Memberships del tenant (003) sobre
/// <see cref="ActorId"/> SIN tipos de Identity en el resultado (AGENTS §3). Dos lecturas con
/// propósitos distintos (contrato del puerto): el pool del ROUND-ROBIN es SOLO Agents activos
/// (<see cref="GetActiveAgentsAsync"/>) y el pool EXTENDIDO de la asignación manual es
/// Agents ∪ TenantAdmin activos (<see cref="GetAssignableUsersAsync"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Orden determinista (D3), independiente del motor</b>: antigüedad de membership
/// (<c>CreatedAt</c> asc) con desempate <c>UserId</c> asc ORDINAL. El orden se aplica EN MEMORIA
/// tras materializar las membresías del tenant (una consulta acotada por organización): (1) el
/// ORDER BY sobre <c>DateTimeOffset</c> no es traducible por el proveedor SQLite (motor
/// sandbox, precedente documentado en <c>EfIncidentRepository.ListPagedAsync</c>) y (2) el
/// orden binario de un <c>uniqueidentifier</c>/uuid NO coincide entre Postgres y SQL Server, de
/// modo que solo el desempate ordinal en memoria garantiza el MISMO pool en ambos motores
/// (rotación estable y reproducible, dual-BD). El volumen por tenant es de orden humano (plan
/// §2: memberships activas del tenant) — materializarlas es proporcional al tenant.
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: el filtro global de la convención (enraizado en
/// <c>FixedfyDbContext.CurrentTenantId</c>) y el parámetro explícito
/// <paramref name="organizationId"/> son las dos barreras; sin <c>IgnoreQueryFilters</c>. Los
/// ids de OTRO tenant jamás aparecen en el resultado (US-2: un assignee ajeno es
/// indistinguible de uno inexistente → el handler responde el MISMO 422
/// <c>Incident.InvalidAssignee</c>, sin oráculo).
/// </para>
/// <para>
/// Los estados de membership se evalúan EN MEMORIA con los VOs canónicos de 003
/// (<see cref="MembershipStatus.Active"/> y <see cref="Role"/>): la consulta SQL solo acota por
/// organización — el VO es opaco en el espacio de consulta (conversor declarado) y la
/// pertenencia a rol/estado es semántica de Domain, no del motor.
/// </para>
/// </remarks>
public sealed class EfAgentPoolResolver(FixedfyDbContext dbContext) : IAgentPoolResolver
{
    public async Task<Result<IReadOnlyList<ActorId>>> GetActiveAgentsAsync(Guid organizationId, CancellationToken cancellationToken = default)
        => Result.Success(await ResolvePoolAsync(organizationId, AgentsOnly, cancellationToken));

    public async Task<Result<IReadOnlyList<ActorId>>> GetAssignableUsersAsync(Guid organizationId, CancellationToken cancellationToken = default)
        => Result.Success(await ResolvePoolAsync(organizationId, AgentsOrAdmins, cancellationToken));

    /// <summary>Filtro del pool del round-robin (D3): SOLO Agents activos.</summary>
    private static bool AgentsOnly(Role role, MembershipStatus status) =>
        status == MembershipStatus.Active && role == Role.Agent;

    /// <summary>Filtro del pool extendido (US-2): Agents ∪ TenantAdmin activos.</summary>
    private static bool AgentsOrAdmins(Role role, MembershipStatus status) =>
        status == MembershipStatus.Active && (role == Role.Agent || role == Role.TenantAdmin);

    private async Task<IReadOnlyList<ActorId>> ResolvePoolAsync(
        Guid organizationId,
        Func<Role, MembershipStatus, bool> membershipFilter,
        CancellationToken cancellationToken)
    {
        Guid organization = organizationId;

        var memberships = await dbContext.Memberships
            .AsNoTracking()
            .Where(membership => (Guid)membership.OrganizationId == organization)
            .ToListAsync(cancellationToken);

        return memberships
            .Where(membership => membershipFilter(membership.Role, membership.Status))
            .OrderBy(membership => membership.CreatedAt)
            .ThenBy(membership => membership.UserId.Value)
            .Select(membership => ActorId.From(membership.UserId.Value))
            .ToList();
    }
}
