using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Contador ATÓMICO del round-robin por <c>(OrganizationId, CategoryId)</c> (spec 007, D3/US-2;
/// tabla <c>AssignmentCounters</c>). PATRÓN del <c>IReferenceCounter</c> de 006: la
/// implementación de Infrastructure (T3) incrementa de forma atómica
/// (<c>ExecuteUpdate</c> + concurrency token + upsert) de modo que dos asignaciones auto
/// concurrentes de la misma categoría consumen índices DISTINTOS.
/// </summary>
/// <remarks>
/// <para>
/// <b>Contrato</b>: devuelve el índice de round-robin consumido por ESTA llamada — el valor del
/// contador ANTES de incrementarlo (primer consumo: 0). Application calcula el asignado como
/// <c>pool[indice mod pool.Count]</c> sobre el pool de <see cref="IAgentPoolResolver.GetActiveAgentsAsync"/>
/// (orden determinista), de modo que consumos consecutivos rotan el pool (US-2).
/// </para>
/// <para>
/// <paramref name="poolCount"/> llega SIEMPRE ≥ 1 (el handler responde
/// <c>Incident.EmptyAgentPool</c> ANTES de consumir índice si el pool está vacío: un consumo sin
/// asignación posible desincronizaría la rotación).
/// </para>
/// <para>
/// <b>Aislamiento de tenant (AGENTS §15)</b>: la clave <c>(organizationId, categoryId)</c> acota
/// la fila; jamás comparte contador entre organizaciones.
/// </para>
/// </remarks>
public interface IAssignmentCounter
{
    /// <summary>Índice del round-robin para esta asignación (0-based; ver remarks).</summary>
    Task<int> NextAsync(Guid organizationId, Guid categoryId, int poolCount, CancellationToken cancellationToken = default);
}
