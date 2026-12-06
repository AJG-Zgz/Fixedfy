using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Almacén EF de refresh tokens (solo hashes SHA-256). La revisión <c>Version</c> (CO-004)
/// convierte la rotación en revocación condicional: dos carreras sobre el mismo token no pueden
/// completarse dos veces.
/// </summary>
public sealed class EfRefreshTokenStore(FixedfyDbContext dbContext) : IRefreshTokenStore
{
    public async Task AddAsync(RefreshToken token, CancellationToken cancellationToken = default)
        => await dbContext.RefreshTokens.AddAsync(token, cancellationToken);

    public Task<RefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public async Task<int> RevokeAllForUserAsync(UserId userId, string reason, CancellationToken cancellationToken = default)
    {
        var tokens = await dbContext.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ToListAsync(cancellationToken);

        var clock = new Infrastructure.Clock.SystemDateTimeProvider();
        foreach (var token in tokens)
        {
            token.Revoke(reason, clock);
        }

        return tokens.Count;
    }

    /// <summary>
    /// TOCTOU-1 (8.12): solo filtros por usuario/actividad, mismos criterios que
    /// <see cref="RevokeAllForUserAsync"/> (el <c>UserId</c> es globalmente único y logout-all
    /// debe revocar TODAS las sesiones del usuario). Sin <c>IgnoreQueryFilters</c>.
    /// </summary>
    public async Task<IReadOnlyList<RefreshToken>> GetActiveByUserAsync(UserId userId, CancellationToken cancellationToken = default)
        => await dbContext.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ToListAsync(cancellationToken);

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            // CO-004 (triage 8.2): la revisión del token cambió bajo nosotros; otra operación ya
            // lo consumió. Las entradas en conflicto se DESACOPLAN del change tracker: si no, el
            // UPDATE fallido queda pendiente y el siguiente SaveChanges del contexto compartido
            // (p. ej. la auditoría del pipeline MediatR) lo re-ejecuta y convierte el 401
            // esperado en un 500.
            foreach (var failedEntry in exception.Entries)
            {
                failedEntry.State = EntityState.Detached;
            }

            // Se traduce al puerto para que el handler decida (TokenReused).
            throw new RefreshTokenConcurrencyException(exception);
        }
    }
}
