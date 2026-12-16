using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;

namespace Fixedfy.Application.Identity.Ports;

/// <summary>
/// Almacén de refresh tokens (solo hashes SHA-256; el valor en claro nunca se persiste).
/// </summary>
public interface IRefreshTokenStore
{
    Task AddAsync(RefreshToken token, CancellationToken cancellationToken = default);

    Task<RefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>Revoca en cascada todos los tokens del usuario (detección de reuso / logout global).</summary>
    Task<int> RevokeAllForUserAsync(UserId userId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// TOCTOU-1 (8.12): lee los refresh tokens aún ACTIVOS del usuario. Permite al logout global
    /// verificar post-guardado que no quedan sesiones vivas (p. ej. un hijo de rotación cuyo
    /// INSERT se confirmó después del último save exitoso). El filtro es por <see cref="UserId"/>
    /// —identificador global único, igual que <see cref="RevokeAllForUserAsync"/>— y sin
    /// <c>IgnoreQueryFilters</c>: respeta los filtros globales del almacén.
    /// </summary>
    Task<IReadOnlyList<RefreshToken>> GetActiveByUserAsync(UserId userId, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    // ------------------------------------------------------------------ Spec 004 (US-6/H-16): lectura de metadatos de sesión
    //
    // Default interface method para NO romper la compilación de implementaciones compartidas con
    // BE-03 (EfRefreshTokenStore y fakes de tests no se editan en BE-02). Es ENTREGA OBLIGATORIA
    // de BE-03.

    /// <summary>
    /// Metadatos de TODAS las sesiones (refresh tokens) del usuario para el export RGPD US-6:
    /// <c>createdAt / expiresAt / revokedAt</c>. SIN hashes, sin secretos, sin IP/UA (mínimos
    /// datos; el export jamás incluye material de autenticación, D6/prohibición §3).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Default</b>: lanza <see cref="NotSupportedException"/> (fail-fast): una export que
    /// devolviera silenciosamente cero sesiones sub-notificaría datos personales del titular. La
    /// implementación real (BE-03, <c>EfRefreshTokenStore</c>) debe sobrescribir este método.
    /// </para>
    /// </remarks>
    Task<IReadOnlyList<RefreshTokenSessionMetadata>> GetSessionMetadataByUserAsync(
        UserId userId,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException(
            "GetSessionMetadataByUserAsync requiere la implementación de BE-03 (EfRefreshTokenStore).");
}

/// <summary>Metadatos de una sesión para el export RGPD (sin hashes/secretos ni IP/UA).</summary>
public sealed record RefreshTokenSessionMetadata(
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt);
