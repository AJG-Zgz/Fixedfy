namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Lectura del trail de auditoría DEL PROPIO ACTOR (spec 004, US-6/H-16): entradas donde
/// <c>ActorId</c> coincide con el usuario exportador, dentro de la ventana solicitada (≤365 días).
/// Implementación en BE-03 (<c>EfAuditLogger</c> o un reader dedicado sobre el mismo DbContext).
/// </summary>
/// <remarks>
/// <para>
/// <b>Justificación de la lectura sin filtro de tenant (S-02/H-16, entrega a BE-03)</b>: el
/// filtro global de <c>AuditLogs</c> es por TENANT, no por actor; el export RGPD es self-service
/// del titular de los datos (el propio actor) y debe reunir sus entradas de todos sus tenant
/// históricos. La implementación debe leer por <c>ActorId</c> SIN el filtro de tenant (camino
/// autorizado exento, con comentario justificativo en el código) y JAMÁS aceptar un
/// <paramref name="actorId"/> distinto del usuario autenticado: Application solo invoca con el
/// id derivado del token (self-service estricto, design §"Contexto multi-tenant").
/// </para>
/// <para>
/// El <c>diff</c> de las entradas NO se expone en el export (US-6 solo lista
/// <c>action/entity/at/ip/user-agent</c>); se evita así re-filtrar contenido libre.
/// </para>
/// </remarks>
public interface IAuditLogReader
{
    /// <summary>Entradas de auditoría del actor en <c>[fromUtc, toUtc]</c>, ordenadas por instante.</summary>
    Task<IReadOnlyList<AuditTrailEntry>> GetByActorAsync(
        Guid actorId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Fila del export de datos personales. <see cref="IpAddress"/> y <see cref="UserAgent"/> son
/// <c>null</c> para entradas históricas anteriores a S-02 (columnas nullable añadidas en 004) y
/// para entradas sin contexto de petición (p. ej. el tick de retención).
/// </summary>
public sealed record AuditTrailEntry(
    string Action,
    string Entity,
    string? EntityId,
    DateTimeOffset OccurredAt,
    string? IpAddress,
    string? UserAgent);
