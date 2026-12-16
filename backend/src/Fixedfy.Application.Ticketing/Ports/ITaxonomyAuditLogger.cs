namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Registro de auditoría de la taxonomía (spec 005, §9). PATRÓN de <c>IAuditLogger</c> de
/// Application.Identity, definido aquí (puerto propio) porque el contexto Ticketing NO
/// referencia a Identity (AGENTS §3, spec §3: Ticketing consume <c>ITenantContext</c> del
/// puerto de Application, jamás tipos de Identity). La implementación de persistencia la hace
/// T3 (Infrastructure), escribiendo en la MISMA tabla <c>AuditLogs</c> del esquema de tenancy.
/// </summary>
/// <remarks>
/// El <see cref="TaxonomyAuditLogEntry.Diff"/> contiene únicamente cambios de taxonomía
/// (nombres/descripciones/orden/estado): la taxonomía no contiene PII por diseño (spec §9).
/// No lleva IP/user-agent: las acciones de taxonomía no son de autenticación (S-02 aplica al
/// pipeline de 002/003/004, que queda intacto).
/// </remarks>
public interface ITaxonomyAuditLogger
{
    Task LogAsync(TaxonomyAuditLogEntry entry, CancellationToken cancellationToken = default);
}

/// <summary>
/// Entrada de auditoría de taxonomía. <paramref name="Action"/> ∈
/// {<c>TaxonomySeeded</c>, <c>CategoryCreated</c>, <c>CategoryUpdated</c>,
/// <c>PriorityCreated</c>, <c>PriorityUpdated</c>} (+ variantes <c>Failed</c> de los comandos,
/// con valor forense, siguiendo el patrón de 002/003). <paramref name="EntityId"/> es
/// <c>null</c> en la semilla (acción agregada sobre el conjunto sembrado).
/// </summary>
public sealed record TaxonomyAuditLogEntry(
    Guid? TenantId,
    Guid? ActorId,
    string Action,
    string Entity,
    string? EntityId,
    string? Diff,
    DateTimeOffset OccurredAt);
