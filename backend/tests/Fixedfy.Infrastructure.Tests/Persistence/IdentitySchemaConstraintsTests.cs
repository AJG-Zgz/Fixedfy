using Fixedfy.Application.Identity.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 8.2 (triage CO-004/CO-006/CO-010): restricciones de esquema de Identity verificadas
/// offline contra SQLite (motor real aplicando la migración). La validación dual-BD real
/// (Postgres/SQL Server) vive en <c>AuthEndpointsDualDatabaseTests</c>.
/// </summary>
public sealed class IdentitySchemaConstraintsTests
{
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    /// <summary>CO-010: insertar un token con usuario inexistente viola la FK (Restrict).</summary>
    [Fact]
    public async Task RefreshToken_UnknownUser_SaveChangesFails()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        db.RefreshTokens.Add(RefreshToken.Create(
            UserId.From(Guid.NewGuid()), // sin fila en Users
            Guid.NewGuid(),
            new string('a', 64),
            null,
            _clock.UtcNow.AddDays(7),
            _clock));

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>CO-010: borrar un usuario con tokens vivos está restringido (Restrict).</summary>
    [Fact]
    public async Task User_DeletedWithLiveTokens_IsRestricted()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        var user = CreateUser();
        db.Users.Add(user);
        db.RefreshTokens.Add(RefreshToken.Create(
            user.Id, user.TenantId!.Value, new string('a', 64), null, _clock.UtcNow.AddDays(7), _clock));
        await db.SaveChangesAsync();

        db.Users.Remove(user);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>
    /// CO-006: el email es único GLOBAL — no puede repetirse aunque el <c>TenantId</c> sea
    /// distinto o NULL (hueco que dejaba el índice compuesto).
    /// </summary>
    [Theory]
    [InlineData(false)] // TenantId distinto
    [InlineData(true)]  // TenantId NULL
    public async Task User_DuplicateEmailAcrossTenants_Rejected(bool nullTenant)
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        var email = Email.Create("dup@fixedfy.test").Value;
        db.Users.Add(CreateUser(email, Guid.NewGuid()));
        db.Users.Add(CreateUser(email, nullTenant ? null : Guid.NewGuid()));

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>
    /// CO-004: carrera de rotación sobre el MISMO token. Dos contextos leen la misma revisión;
    /// el primero rota (200) y el segundo NO puede persistir su rotación: la escritura
    /// condicional (token de concurrencia <c>Version</c>) falla y el almacén la traduce a
    /// <see cref="RefreshTokenConcurrencyException"/>.
    /// </summary>
    [Fact]
    public async Task RefreshToken_ConcurrentRotation_LoserFailsWithConcurrencyToken()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var user = CreateUser();
        await using (var setup = CreateContext(connection))
        {
            setup.Users.Add(user);
            setup.RefreshTokens.Add(RefreshToken.Create(
                user.Id, user.TenantId!.Value, new string('a', 64), null, _clock.UtcNow.AddDays(7), _clock));
            await setup.SaveChangesAsync();
        }

        await using var winner = CreateContext(connection);
        await using var loser = CreateContext(connection);

        var winnerToken = await winner.RefreshTokens.SingleAsync();
        var loserToken = await loser.RefreshTokens.SingleAsync();

        winnerToken.Revoke("Rotated", _clock);
        loserToken.Revoke("Rotated", _clock);

        await winner.SaveChangesAsync();

        var store = new EfRefreshTokenStore(loser);
        await Assert.ThrowsAsync<RefreshTokenConcurrencyException>(() => store.SaveChangesAsync());
    }

    // ---------- helpers ----------

    private User CreateUser() => CreateUser(Email.Create("admin@fixedfy.test").Value, Guid.NewGuid());

    private User CreateUser(Email email, Guid? tenantId) => User.Create(
        email,
        PasswordHash.CreateFromHash("hash"),
        tenantId,
        _clock).Value;

    private static FixedfyDbContext CreateContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        var db = new FixedfyDbContext(options, NullTenantContext.Instance);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
