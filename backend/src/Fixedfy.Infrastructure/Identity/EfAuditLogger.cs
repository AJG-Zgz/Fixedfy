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
            // S-02 (spec 004): persistencia de los metadatos de red de la entrada NUEVA
            // (columnas nullable IpAddress/UserAgent; históricos quedan NULL y el export
            // devolverá null). Son metadatos de conexión ya autorizados por la spec (export
            // S-02/US-6): jamás PII adicional (email, tokens) ni secretos (AGENTS §3).
            IpAddress = entry.IpAddress,
            UserAgent = entry.UserAgent,
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Registro persistente de auditoría (tabla <c>AuditLogs</c>).</summary>
/// <remarks>
/// <para>
/// Spec 004 (S-02, DB-01): columnas nullable <c>IpAddress</c>/<c>UserAgent</c> (≤64/≤512) para
/// entradas NUEVAS; las históricas quedan <c>NULL</c> (el backfill de la migración aditiva no
/// las toca) y el export devolverá <c>null</c> (BE-02). La CAPTURA de estos metadatos es de
/// BE-02/BE-03: aquí solo existe el mapeo. Longitudes calzadas con <c>RefreshToken</c> (002).
/// Nunca se registra PII adicional ni secretos (AGENTS §3).
/// </para>
/// </remarks>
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
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
}
