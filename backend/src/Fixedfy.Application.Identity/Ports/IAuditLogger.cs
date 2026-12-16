namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Registro de auditoría de autenticación (spec 002). <see cref="AuditLogEntry.Diff"/> contiene
/// únicamente metadatos (IP, user-agent, motivo): nunca email, contraseña ni tokens.
/// </summary>
public interface IAuditLogger
{
    Task LogAsync(AuditLogEntry entry, CancellationToken cancellationToken = default);
}

/// <summary>
/// Registro de auditoría de autenticación. <see cref="AuditLogEntry.Diff"/> contiene únicamente
/// metadatos (IP, user-agent, motivo): nunca email, contraseña ni tokens.
/// <see cref="IpAddress"/>/<see cref="UserAgent"/> (S-02, spec 004) son columnas nullable nuevas:
/// <c>null</c> en históricos y en entradas sin contexto de petición (p. ej. el tick de
/// retención); la persistencia real en <c>AuditLogs</c> la completa BE-03 (EfAuditLogger).
/// </summary>
public sealed record AuditLogEntry(
    Guid? TenantId,
    Guid? ActorId,
    string Action,
    string Entity,
    string? EntityId,
    string? Diff,
    DateTimeOffset OccurredAt,
    string? IpAddress = null,
    string? UserAgent = null);
