using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio EF del agregado <see cref="User"/>. La búsqueda por email es PRE-autenticación:
/// en 002 el email es único global y no hay contexto de tenant que aplicar (design §3).
/// <c>User</c> no declara <c>OrganizationId</c>: sin filtro global que aplicar (T2/DB-01).
/// </summary>
public sealed class EfUserRepository(FixedfyDbContext dbContext)
    : Application.Identity.Ports.IUserRepository
{
    public Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
        => dbContext.Users.FirstOrDefaultAsync(u => (string)u.Email == normalizedEmail, cancellationToken);

    public Task<User?> GetByIdAsync(UserId userId, CancellationToken cancellationToken = default)
        => dbContext.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

    /// <summary>
    /// Spec 004 (2FA): carga la raíz CON las colecciones de 2FA hidratadas
    /// (<c>TwoFactorChallenges</c> + <c>RecoveryCodes</c>, delete-orphan en DB-01) y TRACKED.
    /// Obligatoria para todo flujo que MUTA las hijas del agregado (issue/consume de challenge,
    /// consumo de recovery code, desactivación/anonimización): con una carga sin Include el
    /// <c>Clear()</c> del dominio no vería las filas existentes y dejaría huérfanas en BD
    /// (contrato del puerto default en <c>IUserRepository</c>). Patrón H3: el handler muta la
    /// raíz cargada y hace un ÚNICO <see cref="SaveChangesAsync"/>.
    /// </summary>
    public Task<User?> GetByIdWithTwoFactorStateAsync(
        UserId userId,
        CancellationToken cancellationToken = default)
        => dbContext.Users
            .Include(user => user.TwoFactorChallenges)
            .Include(user => user.RecoveryCodes)
            .FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);

    /// <summary>
    /// Spec 004 (verify US-2): localiza el usuario cuyo challenge activo tiene el hash indicado
    /// (Application lo calculó con <c>ChallengeTokenHasher.Hash</c>, SHA-256 hex minúscula; la
    /// columna <c>TwoFactorChallenges.TokenHash</c> es unique, DB-01). JOIN por el hash con la
    /// colección de challenges hidratada y TRACKED (el handler consume/marca fallos vía la
    /// raíz y persiste con un único <c>SaveChanges</c>). Sin filtro de tenant: <c>User</c> no
    /// lleva filtro global y el challenge es global al usuario. Sin coincidencia ⇒
    /// <see langword="null"/> (fail-closed: el verify responde 401 uniforme, sin oráculo).
    /// </summary>
    public Task<User?> FindByChallengeTokenHashAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
        => dbContext.Users
            .Include(user => user.TwoFactorChallenges)
            .Include(user => user.RecoveryCodes)
            .Where(user => user.TwoFactorChallenges.Any(challenge => challenge.TokenHash == tokenHash))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddAsync(User user, CancellationToken cancellationToken = default)
        => await dbContext.Users.AddAsync(user, cancellationToken);

    /// <summary>
    /// H-06/S-05 (traducción de concurrencia): <c>TwoFactorChallenge.FailedCount</c> y
    /// <c>RecoveryCode.UsedAt</c> son tokens de concurrencia (DB-01), de modo que dos verify
    /// paralelos no pueden persistir ambos — EF lanza <c>DbUpdateConcurrencyException</c> y
    /// aquí se traduce al puerto <see cref="UserConcurrencyException"/> (mismo patrón que
    /// <see cref="EfRefreshTokenStore.SaveChangesAsync"/>). Las entradas pendientes del change
    /// tracker se DESACOPLAN: el contexto compartido con la auditoría del pipeline MediatR no
    /// re-ejecutará el lote perdedor en un <c>SaveChanges</c> posterior.
    /// <para>
    /// DB-A-02 (AUD-01): el contexto es COMPARTIDO (auditoría del pipeline, revocaciones del
    /// <see cref="IRefreshTokenStore"/>), así que el lote puede contener entidades FUERA del
    /// agregado User. Solo se traduce cuando TODAS las entradas en conflicto pertenecen al
    /// agregado (<c>Users/TwoFactorChallenges/RecoveryCodes</c>); un conflicto de otra entidad
    /// (p. ej. <c>RefreshToken.Version</c>, CO-004) re-lanza la excepción ORIGINAL — reclasificarla
    /// como «estado del usuario» haría que el verify paralelo respondiera el 401 de challenge
    /// perdido por un conflicto que no lo es.
    /// </para>
    /// </summary>
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            if (!IsUserAggregateConflict(exception))
            {
                throw;
            }

            DetachTrackedEntries();
            throw new UserConcurrencyException(exception);
        }
    }

    /// <summary>
    /// DB-A-02: <see langword="true"/> solo si el conflicto pertenece ÍNTEGRAMENTE al agregado
    /// <see cref="User"/> (raíz + sus dos colecciones hijas de 2FA). Un lote mixto (ambiguo)
    /// se considera FUERA del agregado: la excepción original se propaga sin traducir.
    /// </summary>
    private static bool IsUserAggregateConflict(DbUpdateConcurrencyException exception)
        => exception.Entries.Count > 0
           && exception.Entries.All(entry => entry.Entity is User or TwoFactorChallenge or RecoveryCode);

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
}
