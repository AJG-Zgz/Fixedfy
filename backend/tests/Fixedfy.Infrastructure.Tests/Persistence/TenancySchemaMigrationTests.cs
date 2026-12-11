using Fixedfy.Domain.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 003/DB-01 (H4/H5): la migración <c>AddTenancySchema</c> se aplica REALMENTE (SQLite con
/// <c>MigrateAsync</c>, no <c>EnsureCreated</c>) y materializa el traslado del tenant del seed:
/// organización <c>test-tenant</c> con id estable <c>11111111-1111-1111-1111-111111111111</c> y
/// SIN memberships (el id del usuario del seed se genera en runtime; las memberships las completa
/// el seed idempotente — desviación de T2 aceptada por el orquestador). Los índices únicos
/// globales creados POR LA MIGRACIÓN arbitran slug y membership por usuario. La validación en
/// Postgres/SQL Server reales vive en <see cref="TenancySchemaDualDatabaseTests"/>.
/// </summary>
public sealed class TenancySchemaMigrationTests
{
    /// <summary>Id estable de la organización del seed (DevSeedData.TenantId / H5).</summary>
    private static readonly Guid SeedTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Migration_AppliesOnSqlite_AndBackfillsSeedOrganization()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        await db.Database.MigrateAsync();

        // H5: la organización del seed existe con id estable y slug correcto.
        var organization = await db.Organizations.SingleAsync();
        Assert.Equal(SeedTenantId, organization.Id.Value);
        Assert.Equal(DevSeedData.TenantSlug, (string)organization.Slug);
        Assert.Equal(DevSeedData.OrganizationName, organization.Name);
        Assert.True(organization.IsActive);

        // Sin memberships: el seed las completa en runtime (DevSeedRunner). La carga por
        // navegación no aplica query filters, así que la comprobación es válida sin contexto.
        Assert.Empty(organization.Memberships);
    }

    /// <summary>F-05: el índice único creado por la migración arbitra el slug duplicado.</summary>
    [Fact]
    public async Task Migration_DuplicateSlug_IsRejectedBySchema()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var db = CreateContext(connection);

        await db.Database.MigrateAsync();
        db.Organizations.Add(Organization.Provision(
            "Otra Org",
            DevSeedData.TenantSlug, // MISMO slug que la fila del traslado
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

        var organization = await db.Organizations.SingleAsync();
        Assert.True(organization.AddMembership(
            user.Id,
            Fixedfy.Domain.Identity.ValueObjects.Role.TenantAdmin,
            Fixedfy.Domain.Identity.ValueObjects.MembershipStatus.Active,
            passwordChangeRequired: false,
            new TestClock()).IsSuccess);

        db.Users.Add(user);
        // La membership ya está trackeada a través del agregado cargado (la colección privada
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
