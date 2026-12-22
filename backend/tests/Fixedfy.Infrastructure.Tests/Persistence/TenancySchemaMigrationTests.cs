using Fixedfy.Domain.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 003/DB-01 (H4) + DB-001 (spec 017): la migración <c>AddTenancySchema</c> se aplica REALMENTE
/// (SQLite con <c>MigrateAsync</c>, no <c>EnsureCreated</c>) y <b>NO siembra datos</b>: una BD fresh
/// migrada queda con <c>Organizations</c> a cero filas (el tenant de desarrollo lo crea el seed
/// idempotente <c>DevSeedRunner</c> en runtime, exclusivamente en sandbox). Los índices únicos
/// globales creados POR LA MIGRACIÓN arbitran slug y membership por usuario. La validación en
/// Postgres/SQL Server reales vive en <see cref="TenancySchemaDualDatabaseTests"/>.
/// </summary>
public sealed class TenancySchemaMigrationTests
{
    /// <summary>Slug del tenant del seed (DevSeedData.TenantSlug): la migración NO lo inserta.</summary>
    private const string SeedTenantSlug = "test-tenant";

    [Fact]
    public async Task Migration_AppliesOnSqlite_LeavesZeroOrganizationsOnFreshDatabase()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        await db.Database.MigrateAsync();

        // DB-001 (spec 017): TODAS las migraciones aplicadas sobre BD fresh ⇒ cero organizaciones
        // (el seed de desarrollo vive EXCLUSIVAMENTE en DevSeedRunner, gateado por entorno) y,
        // por tanto, cero memberships.
        Assert.Equal(0, await db.Organizations.CountAsync());
        Assert.Equal(0, await db.Memberships.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>F-05: el índice único creado por la migración arbitra el slug duplicado.</summary>
    [Fact]
    public async Task Migration_DuplicateSlug_IsRejectedBySchema()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        await db.Database.MigrateAsync();

        var organization = Organization.Provision(
            "Primera Org",
            SeedTenantSlug,
            null,
            new TestClock()).Value;
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        // MISMO slug que la primera: la restricción lo rechaza en el esquema.
        db.Organizations.Add(Organization.Provision(
            "Otra Org",
            SeedTenantSlug,
            null,
            new TestClock()).Value);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>F-01: el índice único creado por la migración arbitra la membership duplicada.</summary>
    [Fact]
    public async Task Migration_DuplicateMembershipUserId_IsRejectedBySchema()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        await db.Database.MigrateAsync();

        var user = User.Create(
            Fixedfy.Domain.Identity.ValueObjects.Email.Create("dup-user@fixedfy.test").Value,
            Fixedfy.Domain.Identity.ValueObjects.PasswordHash.CreateFromHash("hash"),
            new TestClock()).Value;

        var organization = Organization.Provision(
            "Primera Org",
            "primera-org",
            null,
            new TestClock()).Value;
        Assert.True(organization.AddMembership(
            user.Id,
            Fixedfy.Domain.Identity.ValueObjects.Role.TenantAdmin,
            Fixedfy.Domain.Identity.ValueObjects.MembershipStatus.Active,
            passwordChangeRequired: false,
            new TestClock()).IsSuccess);

        db.Users.Add(user);
        db.Organizations.Add(organization);
        // La membership ya está trackeada a través del agregado añadido (la colección privada
        // de la raíz): re-add de la organización duplicaría la fila (slug/PK ya en BD).
        await db.SaveChangesAsync();

        // Segunda organización con OTRA membership del MISMO usuario (dos SaveChanges separados:
        // lo que se verifica es la restricción del esquema, no una transacción).
        await using var second = CreateContext(connection);
        var otherOrganization = Organization.Provision(
            "Otra Org",
            "otra-org",
            null,
            new TestClock()).Value;
        Assert.True(otherOrganization.AddMembership(
            user.Id,
            Fixedfy.Domain.Identity.ValueObjects.Role.Agent,
            Fixedfy.Domain.Identity.ValueObjects.MembershipStatus.Active,
            passwordChangeRequired: false,
            new TestClock()).IsSuccess);

        second.Organizations.Add(otherOrganization);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    /// <summary>
    /// Down: la migración es reversible (DropTable de las dos tablas nuevas; no toca Users).
    /// </summary>
    [Fact]
    public async Task Migration_Down_RemovesTenancyTables()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        await db.Database.MigrateAsync();
        await db.Database.GetService<IMigrator>().MigrateAsync("20261204132926_AddIdentitySchema");

        // Users (esquema de 002) sobrevive intacto; Organizations ya no existe.
        await db.Users.CountAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => db.Organizations.CountAsync());
    }

    private static FixedfyDbContext CreateContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        return new FixedfyDbContext(options, NullTenantContext.Instance);
    }

    private sealed class TestClock : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    }
}
