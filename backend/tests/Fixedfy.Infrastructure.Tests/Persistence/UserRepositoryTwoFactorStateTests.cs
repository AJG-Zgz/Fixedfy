using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// DIMs de 004 del repositorio del agregado <c>User</c> (spec 004, BE-03): hidratación de las
/// colecciones de 2FA (patrón H3: carga tracked + un único <c>SaveChanges</c>), lookup del
/// challenge por hash y TRADUCCIÓN de la carrera de concurrencia optimista
/// (<c>DbUpdateConcurrencyException</c> → <see cref="UserConcurrencyException"/>, H-06/S-05)
/// simulada con DOS contextos sobre la misma BD SQLite.
/// </summary>
public sealed class UserRepositoryTwoFactorStateTests : IDisposable
{
    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create();
    private readonly FixedTestClock _clock = new(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task GetByIdWithTwoFactorState_HydratesBothCollections()
    {
        const string challengeHash = "challenge-hash-a";
        var (userId, _) = await SeedEnrolledUserAsync(challengeHash);

        await using var db = _database.CreateContext();
        var repository = new EfUserRepository(db);

        var user = await repository.GetByIdWithTwoFactorStateAsync(UserId.From(userId));

        Assert.NotNull(user);
        Assert.True(user!.TwoFactorEnabled);
        var challenge = Assert.Single(user.TwoFactorChallenges);
        Assert.Equal(challengeHash, challenge.TokenHash);
        Assert.Equal(2, user.RecoveryCodes.Count);
        Assert.All(user.RecoveryCodes, code => Assert.False(code.IsUsed));

        // La raíz queda TRACKED (el handler muta y persiste con un único SaveChanges, H3).
        Assert.Equal(EntityState.Unchanged, db.Entry(user!).State);
    }

    [Fact]
    public async Task FindByChallengeTokenHash_ReturnsUserWithChallengeTracked()
    {
        const string challengeHash = "challenge-hash-b";
        await SeedEnrolledUserAsync(challengeHash);

        await using var db = _database.CreateContext();
        var repository = new EfUserRepository(db);

        var user = await repository.FindByChallengeTokenHashAsync(challengeHash);

        Assert.NotNull(user);
        Assert.True(db.Entry(user!).Navigation("TwoFactorChallenges").IsLoaded);
        Assert.Equal(challengeHash, user!.ActiveTwoFactorChallenge!.TokenHash);
    }

    [Fact]
    public async Task FindByChallengeTokenHash_UnknownHash_ReturnsNull()
    {
        const string challengeHash = "challenge-hash-c";
        await SeedEnrolledUserAsync(challengeHash);

        await using var db = _database.CreateContext();
        var repository = new EfUserRepository(db);

        var user = await repository.FindByChallengeTokenHashAsync("hash-desconocido");

        // Fail-closed: sin coincidencia ⇒ null (el verify responde 401 uniforme, sin oráculo).
        Assert.Null(user);
    }

    /// <summary>La carrera de dos verify paralelos sobre el MISMO challenge: el segundo
    /// <c>SaveChanges</c> pierde (FailedCount es token de concurrencia, DB-01) y el repositorio
    /// lo traduce al puerto <see cref="UserConcurrencyException"/> (H-06/S-05).</summary>
    [Fact]
    public async Task SaveChanges_ConcurrentChallengeFailure_IsTranslatedToUserConcurrency()
    {
        const string challengeHash = "challenge-hash-d";
        var (userId, _) = await SeedEnrolledUserAsync(challengeHash);

        // Dos contextos INDEPENDIENTES sobre la misma BD: cada uno cargó su copia del agregado.
        await using var contextA = _database.CreateContext();
        await using var contextB = _database.CreateContext();
        var repositoryA = new EfUserRepository(contextA);
        var repositoryB = new EfUserRepository(contextB);

        var userA = await repositoryA.GetByIdWithTwoFactorStateAsync(UserId.From(userId));
        var userB = await repositoryB.GetByIdWithTwoFactorStateAsync(UserId.From(userId));
        Assert.NotNull(userA);
        Assert.NotNull(userB);

        // El ganador incrementa FailedCount 0 → 1 y persiste.
        Assert.True(userA!.RecordTwoFactorChallengeFailure(_clock).IsSuccess);
        await repositoryA.SaveChangesAsync();

        // El perdedor persiste con su copia obsoleta (FailedCount original 0): cero filas
        // afectadas ⇒ EF lanza DbUpdateConcurrencyException ⇒ traducción al puerto.
        Assert.True(userB!.RecordTwoFactorChallengeFailure(_clock).IsSuccess);

        await Assert.ThrowsAsync<UserConcurrencyException>(() => repositoryB.SaveChangesAsync());
    }

    /// <summary>El consumo de un recovery code también está protegido por el token
    /// (<c>UsedAt</c>, S-05): la segunda escritura concurrente pierde igual.</summary>
    [Fact]
    public async Task SaveChanges_ConcurrentRecoveryCodeConsumption_IsTranslatedToUserConcurrency()
    {
        const string challengeHash = "challenge-hash-e";
        var (userId, codeHashes) = await SeedEnrolledUserAsync(challengeHash);

        await using var contextA = _database.CreateContext();
        await using var contextB = _database.CreateContext();
        var repositoryA = new EfUserRepository(contextA);
        var repositoryB = new EfUserRepository(contextB);

        var userA = await repositoryA.GetByIdWithTwoFactorStateAsync(UserId.From(userId));
        var userB = await repositoryB.GetByIdWithTwoFactorStateAsync(UserId.From(userId));

        var hash = codeHashes[0];
        Assert.True(userA!.ConsumeRecoveryCode(hash, _clock).IsSuccess);
        await repositoryA.SaveChangesAsync();

        Assert.True(userB!.ConsumeRecoveryCode(hash, _clock).IsSuccess);

        await Assert.ThrowsAsync<UserConcurrencyException>(() => repositoryB.SaveChangesAsync());
    }

    /// <summary>
    /// DB-A-02 (AUD-01): un conflicto de concurrencia en una entidad FUERA del agregado User
    /// (p. ej. <c>RefreshToken.Version</c>, CO-004 — el DbContext es compartido con el almacén de
    /// refresh) NO se traduce a <see cref="UserConcurrencyException"/>: la excepción ORIGINAL
    /// (<c>DbUpdateConcurrencyException</c>) se re-lanza. Reclasificarla haría que los handlers
    /// del agregado (verify, tick) reaccionaran a un conflicto que no es suyo.
    /// </summary>
    [Fact]
    public async Task SaveChanges_RefreshTokenConflict_IsNotTranslatedToUserConcurrency()
    {
        var (userId, _) = await SeedEnrolledUserAsync("challenge-hash-f");

        // Refresh token para el candidato (el DbContext es compartido: el lote del tick lleva
        // revocaciones del almacén de refresh junto a los cambios del agregado User).
        await using (var seed = _database.CreateContext())
        {
            var owner = await seed.Users.SingleAsync(
                candidate => candidate.Id == Fixedfy.Domain.Identity.ValueObjects.UserId.From(userId));
            var token = RefreshToken.Create(
                owner.Id,
                Guid.NewGuid(),
                Fixedfy.Application.Identity.Security.RefreshTokenSecret.Hash("secreto-opaco"),
                null,
                _clock.UtcNow.AddDays(7),
                _clock);
            seed.RefreshTokens.Add(token);
            await seed.SaveChangesAsync();
        }

        // Dos contextos INDEPENDIENTES sobre la misma BD; ambos cargan el MISMO refresh token.
        await using var contextA = _database.CreateContext();
        await using var contextB = _database.CreateContext();

        var tokenA = await contextA.RefreshTokens.SingleAsync(
            token => token.UserId == Fixedfy.Domain.Identity.ValueObjects.UserId.From(userId));
        var tokenB = await contextB.RefreshTokens.SingleAsync(
            token => token.UserId == Fixedfy.Domain.Identity.ValueObjects.UserId.From(userId));

        // El ganador revoca y persiste (Version avanza en BD).
        tokenA.Revoke("ganador", _clock);
        await contextA.SaveChangesAsync();

        // El perdedor persiste con su copia obsoleta: cero filas afectadas ⇒
        // DbUpdateConcurrencyException con la entrada del RefreshToken (NO del agregado User).
        tokenB.Revoke("perdedor", _clock);
        var repositoryB = new EfUserRepository(contextB);

        var exception = await Assert.ThrowsAnyAsync<DbUpdateConcurrencyException>(
            () => repositoryB.SaveChangesAsync());

        Assert.IsNotType<UserConcurrencyException>(exception);
    }

    // ---------- helpers ----------

    /// <summary>Usuario enrolado+confirmado (2FA activo) con un challenge y 2 códigos; devuelve
    /// (userId, hashes de los códigos).</summary>
    private async Task<(Guid UserId, List<string> CodeHashes)> SeedEnrolledUserAsync(string challengeHash)
    {
        await using var db = _database.CreateContext();
        var user = TwoFactorTestUsers.CreateEnrolledAndConfirmed(_clock, "twofactor-repo@fixedfy.test");
        Assert.True(user.ReplaceRecoveryCodes(["hash-code-1", "hash-code-2"], _clock).IsSuccess);
        Assert.True(user.IssueTwoFactorChallenge(challengeHash, TimeSpan.FromMinutes(5), _clock).IsSuccess);

        db.Users.Add(user);
        await db.SaveChangesAsync();

        return (user.Id.Value, ["hash-code-1", "hash-code-2"]);
    }

    public void Dispose() => _database.Dispose();
}
