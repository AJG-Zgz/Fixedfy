namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Registro de auditoría de autenticación (spec 002). <see cref="AuditLogEntry.Diff"/> contiene
/// únicamente metadatos (IP, user-agent, motivo): nunca email, contraseña ni tokens.
/// </summary>
public interface IAuditLogger
{
    Task LogAsync(AuditLogEntry entry, CancellationToken cancellationToken = default);
}

public sealed record AuditLogEntry(
    Guid? TenantId,
    Guid? ActorId,
    string Action,
    string Entity,
    string? EntityId,
    string? Diff,
    DateTimeOffset OccurredAt);
