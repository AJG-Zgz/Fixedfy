using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Domain.Identity;

/// <summary>
/// Entidad hija del agregado <c>User</c> (spec 004, §3): código de recuperación de un solo uso.
/// Se guarda SOLO su hash (HMAC-SHA256 con la clave de protección, D6; Domain no calcula hashes).
/// Se sustituyen EN BLOQUE vía <c>User.ReplaceRecoveryCodes</c>.
/// <para>
/// <b>S-05 (concurrencia)</b>: la atomicidad del consumo ante dos <c>verify</c> paralelos con el
/// mismo código la garantiza T2/DB-01 configurando <c>UsedAt</c> como <b>concurrency token</b> en
/// EF (o <c>UPDATE … WHERE UsedAt IS NULL</c> verificando filas afectadas): el Domain solo marca
/// <c>UsedAt</c> y emite el evento; si la carrera atraviesa este método dos veces, un único
/// <c>SaveChanges</c> persiste y el otro falla con <c>DbUpdateConcurrencyException</c>.
/// </para>
/// </summary>
public sealed class RecoveryCode : Entity<RecoveryCodeId>
{
    public UserId UserId { get; private set; } = null!;
    public string Hash { get; private set; } = null!;
    public DateTimeOffset? UsedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsUsed => UsedAt.HasValue;

    private RecoveryCode() { } // EF Core

    private RecoveryCode(RecoveryCodeId id, UserId userId, string hash, IDateTimeProvider clock)
        : base(id)
    {
        UserId = userId;
        Hash = hash;
        CreatedAt = clock.UtcNow;
    }

    /// <summary>
    /// Fábrica interna: solo la raíz <c>User</c> la invoca. El hash vacío es una violación de
    /// contrato de Application (nunca existe el código en claro aquí), por lo que se lanza
    /// <see cref="ArgumentException"/> (patrón de <c>RefreshToken.Create</c>); la validez de la
    /// colección (no vacíos, sin duplicados, ≥1) la devuelve la raíz como <c>Result</c>.
    /// </summary>
    internal static RecoveryCode Create(UserId userId, string hash, IDateTimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(hash))
            throw new ArgumentException("Recovery code hash is required", nameof(hash));

        return new RecoveryCode(RecoveryCodeId.Create(), userId, hash, clock);
    }

    /// <summary>Marca el consumo (un solo uso). La emisión del evento vive en la raíz.</summary>
    internal void MarkUsed(DateTimeOffset usedAt) => UsedAt = usedAt;
}
