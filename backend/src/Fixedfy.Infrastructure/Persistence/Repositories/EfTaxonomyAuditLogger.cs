using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Persistencia del registro de auditoría de la taxonomía (spec 005, §9, tarea T3): implementa
/// el puerto PROPIO de Ticketing <see cref="ITaxonomyAuditLogger"/> escribiendo en la MISMA
/// tabla <c>AuditLogs</c> del pipeline de 002/003/004 (misma decisión del implementador de T2:
/// la auditoría es una sola), con el patrón de <c>EfAuditLogger</c> de Identity.
/// </summary>
/// <remarks>
/// <para>
/// <c>IpAddress</c>/<c>UserAgent</c> → <see langword="null"/> SIEMPRE (S-02 de 004 aplica al
/// pipeline de autenticación): las acciones de taxonomía no son eventos de autenticación
/// (XML-doc del puerto). Ambas columnas son nullable desde la migración
/// <c>AddTwoFactorAndRetention</c>, así que la escritura es aditiva y los históricos no
/// cambian.
/// </para>
/// <para>
/// El diff llega ya acotado por el behavior de Application (<c>TaxonomyAuditingBehavior</c>,
/// límite 2048 = columna <c>AuditLogs.Diff</c>) y no contiene PII: la taxonomía no la contiene
/// por diseño (spec §9). La fila respeta el contrato de aislamiento de
/// <see cref="AuditLogRecord"/> (filtro por <c>TenantId</c> declarado explícitamente en
/// <see cref="FixedfyDbContext.OnModelCreating"/>): con <c>TenantId == null</c> la entrada no
/// sería visible por ninguna consulta (mismo contrato de huérfanos).
/// </para>
/// </remarks>
public sealed class EfTaxonomyAuditLogger(FixedfyDbContext dbContext) : ITaxonomyAuditLogger
{
    public async Task LogAsync(TaxonomyAuditLogEntry entry, CancellationToken cancellationToken = default)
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
            // acciones de taxonomía no son de autenticación → NULL (contrato del puerto).
            IpAddress = null,
            UserAgent = null,
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
