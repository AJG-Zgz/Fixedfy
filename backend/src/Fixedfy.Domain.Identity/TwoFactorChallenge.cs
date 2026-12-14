using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity;

/// <summary>
/// Entidad hija del agregado <c>User</c> (spec 004, §3): challenge de login de 2FA con token
/// opaco guardado SOLO como hash (SHA-256, lo calcula Application/Infrastructure con
/// <c>RandomNumberGenerator</c> ≥128 bits, S-07; Domain no genera tokens ni aleatoriedad).
/// Máximo UNO activo por usuario: uno nuevo reemplaza al anterior (la raíz gestiona la
/// colección; <c>internal</c> como <c>Membership</c>). El tiempo entra por
/// <c>IDateTimeProvider</c> (AGENTS §4); el hash, la expiración y el umbral de fallos los
/// EVALÚA Application (D6): esta entidad solo expone el estado.
/// </summary>
public sealed class TwoFactorChallenge : Entity<TwoFactorChallengeId>
{
    /// <summary>
    /// Número de fallos que inutilizan el challenge (spec §3/US-2: la 5ª respuesta es
    /// <c>403 TwoFactorLocked</c>). Constante de dominio: Application no la elige.
    /// </summary>
    public const int MaxFailedAttempts = 5;

    public UserId UserId { get; private set; } = null!;
    public string TokenHash { get; private set; } = null!;
    public DateTimeOffset ExpiresAt { get; private set; }
    public int FailedCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Tras <see cref="MaxFailedAttempts"/> fallos el challenge queda inutilizable.</summary>
    public bool IsLocked => FailedCount >= MaxFailedAttempts;

    /// <summary>La expiración la evalúa Application contra este estado (D6).</summary>
    public bool IsExpired(IDateTimeProvider clock) => ExpiresAt <= clock.UtcNow;

    private TwoFactorChallenge() { } // EF Core

    private TwoFactorChallenge(TwoFactorChallengeId id, UserId userId, string tokenHash, TimeSpan ttl, IDateTimeProvider clock)
        : base(id)
    {
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAt = clock.UtcNow;
        ExpiresAt = clock.UtcNow.Add(ttl);
    }

    /// <summary>
    /// Fábrica interna: solo la raíz <c>User</c> la invoca. El hash vacío es una violación de
    /// contrato de Application (nunca hay token en claro, solo su hash), por lo que se lanza
    /// <see cref="ArgumentException"/> en lugar de devolver <c>Result</c> (patrón de
    /// <c>RefreshToken.Create</c>); la validez del TTL sí se devuelve como <c>Result</c> en la raíz.
    /// </summary>
    internal static TwoFactorChallenge Create(UserId userId, string tokenHash, TimeSpan ttl, IDateTimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new ArgumentException("Token hash is required", nameof(tokenHash));

        if (ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl), "Challenge TTL must be positive");

        return new TwoFactorChallenge(TwoFactorChallengeId.Create(), userId, tokenHash, ttl, clock);
    }

    /// <summary>Incrementa el contador de fallos (la emisión del evento vive en la raíz).</summary>
    internal void RecordFailure() => FailedCount++;
}
