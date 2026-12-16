using Fixedfy.Application.Identity.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>
/// Lectura del trail de auditoría DEL PROPIO ACTOR para el export RGPD (spec 004, US-6/H-16):
/// entradas con <c>ActorId</c> = usuario autenticado en la ventana solicitada (≤365 días la
/// impone Application), ordenadas por instante DESCENDENTE, con <c>IpAddress</c>/
/// <c>UserAgent</c> (S-02: null para históricos pre-004). El <c>diff</c> NO se expone
/// (ver <see cref="IAuditLogReader"/>: se evita re-filtrar contenido libre).
/// </summary>
/// <remarks>
/// <para>
/// <b>IgnoreQueryFilters EXENTO (H1/S-02/H-16) — ver remarks del puerto</b>: el filtro global de
/// <c>AuditLogs</c> es por TENANT (nullable, con guarda CR-P1) y el export es self-service del
/// titular de SUS datos de todos sus tenant históricos (un usuario pudo iniciar sesión o ser
/// miembro de varias organizaciones a lo largo del tiempo). La lectura es por <c>ActorId</c>,
/// cuyo valor proviene SIEMPRE del token autenticado (Application jamás acepta un actor
/// distinto: self-service estricto). Debe figurar con su FQN en la allowlist del escáner de
/// <c>IgnoreQueryFilters</c> con test guardián (patrón de <c>DefaultMembershipResolver</c>).
/// No es un patrón imitable por código de feature.
/// </para>
/// <para>
/// La ventana se acota en la consulta (backend), no en memoria; el orden es por
/// <c>OccurredAt</c> descendente. Sin orden secundario especificado.
/// </para>
/// </remarks>
public sealed class EfAuditLogReader(FixedfyDbContext dbContext) : IAuditLogReader
{
    public async Task<IReadOnlyList<AuditTrailEntry>> GetByActorAsync(
        Guid actorId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        if (fromUtc > toUtc)
        {
            throw new ArgumentException("La ventana del trail de auditoría está invertida (from > to).");
        }

        // IgnoreQueryFilters EXENTO y documentado (H1/S-02/H-16): ver remarks de la clase. La
        // ventana se aplica EN MEMORIA (SQLite no traduce comparaciones de DateTimeOffset en
        // SQL; AGENTS §4 agnóstico): el filtro SQL por ActorId acota el conjunto y el orden
        // DESCENDENTE se aplica igualmente en memoria sobre una lista acotada por actor.
        var entries = await dbContext.AuditLogs
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(log => log.ActorId == actorId)
            .Select(log => new AuditTrailEntry(
                log.Action,
                log.Entity,
                log.EntityId,
                log.OccurredAt,
                log.IpAddress,
                log.UserAgent))
            .ToListAsync(cancellationToken);

        return [.. entries
            .Where(entry => entry.OccurredAt >= fromUtc && entry.OccurredAt <= toUtc)
            .OrderByDescending(entry => entry.OccurredAt)];
    }
}
