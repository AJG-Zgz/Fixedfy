using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Persistencia del registro de auditoría de INCIDENCIAS (spec 006, §8/§9; tarea T3):
/// implementa el puerto PROPIO de Ticketing <see cref="IIncidentAuditLogger"/> escribiendo en la
/// MISMA tabla <c>AuditLogs</c> del pipeline de 002/003/004/005, con el patrón de
/// <see cref="EfTaxonomyAuditLogger"/> (a su vez réplica de <c>EfAuditLogger</c> de Identity).
/// </summary>
/// <remarks>
/// <para>
/// <c>IpAddress</c>/<c>UserAgent</c> → <see langword="null"/> SIEMPRE (S-02 aplica al pipeline
/// de autenticación): la creación de incidencias no es un evento de autenticación (contrato del
/// puerto). El diff llega ya acotado por el behavior de Application
/// (<c>IncidentAuditingBehavior</c>, límite 2048 = columna <c>AuditLogs.Diff</c>) y SIN PII:
/// referencia/título/ids de taxonomía — sin descripción Markdown ni emails (D8).
/// </para>
/// <para>
/// La fila respeta el contrato de aislamiento de <see cref="AuditLogRecord"/> (filtro por
/// <c>TenantId</c> declarado explícitamente en <see cref="FixedfyDbContext.OnModelCreating"/>):
/// con <c>TenantId == null</c> la entrada no sería visible por ninguna consulta (mismo contrato
/// de huérfanos). El save es el propio del contexto scoped: la auditoría entra DESPUÉS del
/// commit del caso de uso (pipeline MediatR), sin tocar el árbol transaccional del contador.
/// </para>
/// </remarks>
public sealed class EfIncidentAuditLogger(FixedfyDbContext dbContext) : IIncidentAuditLogger
{
    public async Task LogAsync(IncidentAuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        dbContext.AuditLogs.Add(new AuditLogRecord
        {
            Id = Guid.NewGuid(),
            TenantId = entry.TenantId,
            ActorId = entry.ActorId,
            Action = entry.Action,
            Entity = entry.Entity,
            EntityId = entry.EntityId,
            Diff = entry.Diff,
            OccurredAt = entry.OccurredAt,
            // S-02: metadatos de red SOLO del pipeline de autenticación (002/003/004); las
            // acciones de incidencias no son de autenticación → NULL (contrato del puerto).
            IpAddress = null,
            UserAgent = null,
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
