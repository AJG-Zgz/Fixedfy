using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity;

/// <summary>
/// Token de refresco opaco (spec 002). En persistencia solo se guarda su hash SHA-256;
/// el valor en claro nunca toca la base de datos ni los logs.
/// </summary>
public sealed class RefreshToken : Entity<RefreshTokenId>
{
    public UserId UserId { get; private set; } = null!;
    public Guid TenantId { get; private set; }
    public string TokenHash { get; private set; } = null!;
    public string? PreviousTokenHash { get; private set; }

    /// <summary>
    /// Revisión optimista de la fila (CO-004, triage 8.2). EF la usa como token de concurrencia:
    /// la rotación/revocación solo persiste si la versión sigue siendo la leída, de modo que dos
    /// peticiones que consumen el MISMO token no pueden rotarlo dos veces (revocación condicional).
    /// </summary>
    public int Version { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevokedReason { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }

    private RefreshToken() { } // EF Core

    private RefreshToken(
        RefreshTokenId id,
        UserId userId,
        Guid tenantId,
        string tokenHash,
        string? previousTokenHash,
        DateTimeOffset expiresAt,
        DateTimeOffset createdAt,
        string? ipAddress,
        string? userAgent)
        : base(id)
    {
        UserId = userId;
        TenantId = tenantId;
        TokenHash = tokenHash;
        PreviousTokenHash = previousTokenHash;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
        IpAddress = ipAddress;
        UserAgent = userAgent;
    }

    public static RefreshToken Create(
        UserId userId,
        Guid tenantId,
        string tokenHash,
        string? previousTokenHash,
        DateTimeOffset expiresAt,
        IDateTimeProvider clock,
        string? ipAddress = null,
        string? userAgent = null)
    {
        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new ArgumentException("Token hash is required", nameof(tokenHash));

        return new RefreshToken(
            RefreshTokenId.Create(),
            userId,
            tenantId,
            tokenHash,
            previousTokenHash,
            expiresAt,
            clock.UtcNow,
            ipAddress,
            userAgent);
    }

    public bool IsRevoked => RevokedAt.HasValue;

    public bool IsExpired(IDateTimeProvider clock) => ExpiresAt <= clock.UtcNow;

    public bool IsActive(IDateTimeProvider clock) => !IsRevoked && !IsExpired(clock);

    public void Revoke(string reason, IDateTimeProvider clock)
    {
        if (IsRevoked)
            return;

        RevokedAt = clock.UtcNow;
        RevokedReason = reason;
        Version++;
    }
}
