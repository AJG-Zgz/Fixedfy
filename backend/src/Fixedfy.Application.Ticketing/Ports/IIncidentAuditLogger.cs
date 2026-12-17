namespace Fixedfy.Application.Ticketing.Ports;

/// <summary>
/// Registro de auditoría de incidencias (spec 006, §8/§9). PATRÓN de
/// <see cref="ITaxonomyAuditLogger"/> de 005 (a su vez réplica de <c>IAuditLogger</c> de
/// Application.Identity): puerto PROPIO porque el contexto Ticketing NO referencia a Identity
/// (AGENTS §3). La implementación de persistencia la hace T3 (Infrastructure), escribiendo en la
/// MISMA tabla <c>AuditLogs</c> del esquema de tenancy — el behavior de taxonomía queda intacto.
/// </summary>
/// <remarks>
/// El <see cref="IncidentAuditLogEntry.Diff"/> contiene únicamente
/// referencia/título/ids de taxonomía (el comportamiento de
/// <c>Behaviors.IncidentAuditingBehavior</c>): SIN descripción Markdown (contenido libre del
/// usuario — riesgo de PII y tamaño) y SIN emails (los diffs usan ids, D8). No lleva
/// IP/user-agent: la creación de incidencias no es una acción de autenticación (S-02 aplica al
/// pipeline de 002/003/004, que queda intacto).
/// </remarks>
public interface IIncidentAuditLogger
{
    Task LogAsync(IncidentAuditLogEntry entry, CancellationToken cancellationToken = default);
}

/// <summary>
/// Entrada de auditoría de incidencias. <paramref name="Action"/> ∈ {<c>IncidentCreated</c>,
/// <c>IncidentCreateFailed</c>} (con valor forense en la variante Failed, patrón de 002/003/005).
/// Las LECTURAS (listado/detalle) no se auditan (§9, patrón de 005). <paramref name="EntityId"/>
/// es <c>null</c> en los intentos fallidos (no se creó nada).
/// </summary>
public sealed record IncidentAuditLogEntry(
    Guid? TenantId,
    Guid? ActorId,
    string Action,
    string Entity,
    string? EntityId,
    string? Diff,
    DateTimeOffset OccurredAt);
