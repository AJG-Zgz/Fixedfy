using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Resolvedor del pool de asignación (spec 007, D3/US-2; plan §2). Ticketing NO conoce Identity
/// (AGENTS §3): Infrastructure (T3) implementa este puerto proyectando las Memberships ACTIVAS del
/// tenant sobre Users, SIN tipos de Identity en Application.
/// </summary>
/// <remarks>
/// <para>
/// <b>Dos lecturas con propósitos distintos</b>:
/// <list type="bullet">
/// <item><see cref="GetActiveAgentsAsync"/> — pool del ROUND-ROBIN (D3): SOLO Agents activos. Los
/// TenantAdmin se asignan manualmente, nunca por rotación (pool estable y predecible).</item>
/// <item><see cref="GetAssignableUsersAsync"/> — pool EXTENDIDO para la asignación MANUAL (US-2):
/// Agents activos ∪ TenantAdmin activos. Un assignee que no esté en esta lista (Reporter,
/// inactivo o de otro tenant) es indistinguible de uno inexistente →
/// <see cref="Commands.AssignIncidentCommandHandler"/> responde el MISMO 422
/// <c>Incident.InvalidAssignee</c> (sin oráculo).</item>
/// </list>
/// </para>
/// <para>
/// <b>Orden determinista (D3)</b>: por antigüedad de membership (<c>CreatedAt</c> asc), desempate
/// <c>UserId</c> asc — ordinal, independiente del motor (dual-BD). El round-robin es
/// <c>pool[índice mod count]</c> con el contador de <see cref="IAssignmentCounter"/>, de modo que
/// el orden fijo hace la rotación estable entre peticiones.
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: el <paramref name="organizationId"/> acota la
/// consulta; jamás devuelve miembros de otra organización.
/// </para>
/// </remarks>
public interface IAgentPoolResolver
{
    /// <summary>
    /// Agents ACTIVOS del tenant, ordenados por antigüedad de membership (CreatedAt asc, desempate
    /// UserId asc) — pool del round-robin (D3). Vacío ⇒ tenant sin Agents ⇒
    /// <see cref="Commands.AssignIncidentCommandHandler"/> responde 422
    /// <c>Incident.EmptyAgentPool</c>.
    /// </summary>
    Task<Result<IReadOnlyList<ActorId>>> GetActiveAgentsAsync(Guid organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pool EXTENDIDO de asignación manual (US-2): Agents activos ∪ TenantAdmin activos del
    /// tenant, mismo orden determinista. La membresía en esta lista es la ÚNICA condición para
    /// aceptar un <c>assignee-id</c> manual (self-assignment incluido).
    /// </summary>
    Task<Result<IReadOnlyList<ActorId>>> GetAssignableUsersAsync(Guid organizationId, CancellationToken cancellationToken = default);
}
