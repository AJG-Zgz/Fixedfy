using Fixedfy.Application.Identity.Ports;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Identity;

/// <summary>Persistencia del registro de auditoría de autenticación (spec 002).</summary>
public sealed class EfAuditLogger(FixedfyDbContext dbContext) : IAuditLogger
{
    public async Task LogAsync(AuditLogEntry entry, CancellationToken cancellationToken = default)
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
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Registro persistente de auditoría (tabla <c>AuditLogs</c>).</summary>
public sealed class AuditLogRecord
{
    public Guid Id { get; set; }
    public Guid? TenantId { get; set; }
    public Guid? ActorId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Entity { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? Diff { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}
