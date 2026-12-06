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
}
