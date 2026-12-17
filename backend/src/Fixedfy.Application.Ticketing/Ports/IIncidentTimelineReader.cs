namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Proyección READ-ONLY del timeline de una incidencia (spec 007, D4/US-4): los AuditLogs de la
/// incidencia (acciones <c>IncidentCreated</c>, <c>IncidentStateChanged</c>,
/// <c>IncidentAssigned</c>, <c>IncidentCommented</c>) transformados en entradas presentables.
/// SIN tabla nueva NI doble escritura: la auditoría de cada mutación (pipeline de 003/006) es la
/// ÚNICA fuente de verdad; la proyección es solo lectura.
/// </summary>
/// <remarks>
/// <para>
/// <b>Reparto del filtrado de internos (D9 en lectura, sin oráculo)</b>: Application decide el
/// flag <paramref name="includeInternal"/> con el permiso <c>Incident:CommentInternal</c> del
/// caller (querie de detalle) y el READER filtra las entradas derivadas de comentarios internos.
/// Application JAMÁS re-filtra el timeline (una sola decisión, un solo punto); el filtrado de los
/// COMENTARIOS de la conversación sí vive en Application (<see cref="Queries.IncidentDetail"/>).
/// El cuerpo es indistinguible entre "no visible" y "no existe" (la entrada simplemente no
/// aparece).
/// </para>
/// <para>
/// <b>Contrato de proyección (T3)</b>: ≤50 entradas, orden DESC por <c>OccurredAt</c>
/// (desempate determinista que decida T3, p. ej. id), tenant-scoped por
/// <paramref name="organizationId"/> y <paramref name="entityId"/> = id de la incidencia;
/// actor-email resuelto por join con Users del MISMO tenant (D8: dato interno del tenant, nunca
/// fuera de él); <c>Summary</c> estructurado por acción (plan §8: los diffs internos NUNCA se
/// exponen crudos; sin body de comentarios ni emails en los datos proyectados más allá del
/// actor-email declarado en US-4).
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: una incidencia de otro tenant devuelve lista vacía
/// (indistinguible de una sin historial — sin oráculo).
/// </para>
/// </remarks>
public interface IIncidentTimelineReader
{
    /// <summary>
    /// Proyección del timeline de la incidencia (≤50, DESC). Con
    /// <paramref name="includeInternal"/> en <see langword="false"/> las entradas derivadas de
    /// comentarios internos NO aparecen (D9 en lectura).
    /// </summary>
    Task<IReadOnlyList<TimelineEntry>> GetTimelineAsync(Guid organizationId, Guid incidentId, bool includeInternal, CancellationToken cancellationToken = default);
}

/// <summary>
/// Entrada de timeline del detalle (spec 007 US-4): <c>{at, action, actor-email, summary}</c>.
/// El <c>Summary</c> lo genera la proyección de Infrastructure (T3) por acción — texto
/// estructurado SIN PII más allá del email del actor (dicho email es dato interno del tenant,
/// D8) y SIN el cuerpo de los comentarios.
/// </summary>
public sealed record TimelineEntry(
    DateTimeOffset At,
    string Action,
    string ActorEmail,
    string Summary);
