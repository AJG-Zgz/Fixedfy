using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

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

    /// <summary>
    /// Spec 004 (US-6/H-16): metadatos de TODAS las sesiones del usuario para el export RGPD —
    /// <c>createdAt / expiresAt / revokedAt</c> — con proyección SIN hashes, sin secretos y sin
    /// IP/UA (mínimos datos: el export jamás incluye material de autenticación, D6/AGENTS §3).
    /// Lectura por <c>UserId</c> (único global, sin filtro de tenant que aplicar en
    /// <c>RefreshTokens</c>) y <c>AsNoTracking</c>: es una lectura de export, no una mutación.
    /// </summary>
    public async Task<IReadOnlyList<RefreshTokenSessionMetadata>> GetSessionMetadataByUserAsync(
        UserId userId,
        CancellationToken cancellationToken = default)
    {
        var sessions = await dbContext.RefreshTokens
            .AsNoTracking()
            .Where(token => token.UserId == userId)
            .Select(token => new RefreshTokenSessionMetadata(
                token.CreatedAt,
                token.ExpiresAt,
                token.RevokedAt))
            .ToListAsync(cancellationToken);

        // Orden en MEMORIA (no SQL): el ORDER BY sobre DateTimeOffset no es traducible en todos
        // los proveedores (SQLite) y la agnóstica de motor manda (AGENTS §4); la lista está
        // acotada por usuario, de modo que el ordenado en cliente es inocuo.
        return [.. sessions.OrderBy(session => session.CreatedAt)];
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            // CO-004 (triage 8.2) + rotación atómica (change `identity-refresh-atomic-rotation`):
            // la revisión del token cambió bajo nosotros; otra operación ya lo consumió. Se
            // DESACOPLAN TODAS las entradas pendientes del change tracker —el UPDATE fallido Y la
            // INSERT del hijo de la rotación perdedora—: si solo se desacoplara el UPDATE, el
            // siguiente SaveChanges del contexto compartido (p. ej. la auditoría del pipeline
            // MediatR, que guarda con este MISMO DbContext tras el handler) confirmaría el hijo
            // del PERDEDOR como token activo y reabriría la ventana R-1. Con el commit indivisible
            // del hijo (tarea 1.1) más este descarte, el hijo solo puede existir si su padre ganó.
            DetachTrackedEntries();

            // Se traduce al puerto para que el handler decida (TokenReused).
            throw new RefreshTokenConcurrencyException(exception);
        }
        catch (Exception exception) when (IsDeadlockVictim(exception))
        {
            // Rotación atómica (change `identity-refresh-atomic-rotation`): el motor eligió ESTA
            // transacción como víctima de deadlock (SQL Server error 1205 / Postgres SQLSTATE
            // 40P01; ambos motores la exponen como DbException, directamente o envuelta en
            // DbUpdateException por EF). El puerto traduce al MISMO contrato que la concurrencia
            // optimista: desde Application, RefreshTokenConcurrencyException significa "carrera
            // perdida o víctima de deadlock" y el handler termina limpio (refresh ⇒ TokenReused,
            // logout-all ⇒ reintento), nunca un 500. Como la transacción se abortó, las entradas
            // del change tracker se desacoplan: un SaveChanges posterior del contexto compartido
            // no re-ejecuta el lote abortado.
            DetachTrackedEntries();

            throw new RefreshTokenConcurrencyException(exception);
        }
    }

    private void DetachTrackedEntries()
    {
        foreach (var entry in dbContext.ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Detached)
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// Reconoce la víctima de deadlock del motor ACTIVO sin SQL crudo: los códigos específicos
    /// (1205 SQL Server, 40P01 Postgres) viven SOLO en Infrastructure (AGENTS.md §2). Los motores
    /// pueden envolver la víctima (NpgsqlException → PostgresException; DbUpdateException →
    /// SqlException), así que la búsqueda es recursiva por el árbol de inner exceptions. Cualquier
    /// otro error devuelve <c>false</c> y se propaga INTACTO (no se traduce ni se enmascara).
    /// </summary>
    private static bool IsDeadlockVictim(Exception? exception)
    {
        switch (exception)
        {
            case SqlException sqlException:
                return sqlException.Number == 1205;
            case PostgresException postgresException:
                return postgresException.SqlState == "40P01";
            case { InnerException: not null }:
                return IsDeadlockVictim(exception.InnerException);
            default:
                return false;
        }
    }
}
