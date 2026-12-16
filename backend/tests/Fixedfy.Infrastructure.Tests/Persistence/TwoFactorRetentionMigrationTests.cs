using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 004/DB-01 (offline, SQLite con <c>MigrateAsync</c> — no <c>EnsureCreated</c>): la
/// migración aditiva <c>AddTwoFactorAndRetention</c> se aplica de verdad y materializa:
/// <list type="bullet">
/// <item>backfill S-04 del reloj de retención (<c>DeactivatedAt</c> = instante del despliegue,
/// capturado UNA vez; las <c>Active</c> quedan NULL) sobre una BD simulada pre-004,</item>
/// <item>columnas <c>AuditLogs.IpAddress/UserAgent</c> nullable con históricos NULL (S-02),</item>
/// <item>round-trip del estado 2FA (cifra del VO <c>TwoFactorSecret</c>, hijos, carga selectiva
/// ARCH-01 §4.2, delete-orphan),</item>
/// <item>restricción única <c>UX_TwoFactorChallenges_TokenHash</c> (regla §6-1),</item>
/// <item>tokens de concurrencia S-05/H-06 (<c>RecoveryCode.UsedAt</c>,
/// <c>TwoFactorChallenge.FailedCount</c>): segunda escritura ⇒ <c>DbUpdateConcurrencyException</c>,</item>
/// <item>reversibilidad (Down + re-Up).</item>
/// </list>
/// La validación en Postgres/SQL Server reales vive en
/// <see cref="TwoFactorRetentionDualDatabaseTests"/>.
/// </summary>
public sealed class TwoFactorRetentionMigrationTests
{
    /// <summary>Última migración PRE-004: punto de partida de las BD simuladas del backfill.</summary>
    private const string Pre004TargetMigration = "20261210131449_RemoveUserTenantId";

    // ---------- Backfill S-04 + columnas de auditoría S-02 ----------

    /// <summary>
    /// BD pre-004 con dos memberships Deactivated y una Active: la migración fija
    /// <c>DeactivatedAt</c> de las desactivadas al MISMO instante del despliegue (capturado una
    /// vez) y deja NULL la activa; el histórico de auditoría queda con metadatos de red NULL y
    /// una entrada nueva los puede llevar.
    /// </summary>
    [Fact]
    public async Task Migration_BackfillsDeactivatedMemberships_AndAddsAuditNetworkColumns()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        await using var bootstrap = CreateContext(connection, NullTenantContext.Instance);
        await bootstrap.Database.GetService<IMigrator>().MigrateAsync(Pre004TargetMigration);

        var organizationId = Guid.NewGuid();
        var deactivatedUserId1 = Guid.NewGuid();
        var deactivatedUserId2 = Guid.NewGuid();
        var activeUserId = Guid.NewGuid();
        Pre004RawSchemaSeeder.InsertOrganization(connection, organizationId, "pre-004-org");
        Pre004RawSchemaSeeder.InsertUser(connection, deactivatedUserId1, "deactivated-1@fixedfy.test");
        Pre004RawSchemaSeeder.InsertUser(connection, deactivatedUserId2, "deactivated-2@fixedfy.test");
        Pre004RawSchemaSeeder.InsertUser(connection, activeUserId, "active@fixedfy.test");
        Pre004RawSchemaSeeder.InsertMembership(connection, Guid.NewGuid(), organizationId, deactivatedUserId1, "Deactivated");
        Pre004RawSchemaSeeder.InsertMembership(connection, Guid.NewGuid(), organizationId, deactivatedUserId2, "Deactivated");
        Pre004RawSchemaSeeder.InsertMembership(connection, Guid.NewGuid(), organizationId, activeUserId, "Active");
        Pre004RawSchemaSeeder.InsertAuditLog(connection, Guid.NewGuid(), organizationId, "LoginFailed");

        var deploymentStart = DateTimeOffset.UtcNow;
        await using var migrationContext = CreateContext(connection, NullTenantContext.Instance);
        await migrationContext.Database.MigrateAsync();
        var deploymentEnd = DateTimeOffset.UtcNow;

        // S-04 (lectura con el tenant de las memberships: el filtro global sigue intacto).
        await using var readContext = CreateContext(connection, new TestTenantContext(organizationId));
        var memberships = await readContext.Memberships.ToListAsync();

        Assert.Equal(3, memberships.Count);

        var deactivated = memberships
            .Where(membership => membership.Status.Value == MembershipStatus.Deactivated.Value)
            .ToList();
        Assert.Equal(2, deactivated.Count);
        Assert.All(deactivated, membership => Assert.NotNull(membership.DeactivatedAt));

        // Capturado UNA vez: ambas filas comparten el MISMO instante (no now() por fila).
        Assert.Equal(deactivated[0].DeactivatedAt, deactivated[1].DeactivatedAt);

        // La ventana de retención arranca en el despliegue, no antes ni después.
        Assert.InRange(
            deactivated[0].DeactivatedAt!.Value,
            deploymentStart.AddSeconds(-5),
            deploymentEnd.AddSeconds(5));

        var active = memberships.Single(membership => membership.Status.Value == MembershipStatus.Active.Value);
        Assert.Null(active.DeactivatedAt);

        // S-02: el histórico pre-004 queda NULL; una entrada nueva sí transporta los metadatos.
        var historicAudit = await readContext.AuditLogs.SingleAsync(log => log.Action == "LoginFailed");
        Assert.Null(historicAudit.IpAddress);
        Assert.Null(historicAudit.UserAgent);

        readContext.AuditLogs.Add(new Fixedfy.Infrastructure.Identity.AuditLogRecord
        {
            Id = Guid.NewGuid(),
            TenantId = organizationId,
            Action = "TwoFactorActivated",
            Entity = "User",
            OccurredAt = DateTimeOffset.UtcNow,
            IpAddress = "203.0.113.7",
            UserAgent = "Firefox/141",
        });
        await readContext.SaveChangesAsync();

        await using var verifyContext = CreateContext(connection, new TestTenantContext(organizationId));
        var newAudit = await verifyContext.AuditLogs.SingleAsync(log => log.Action == "TwoFactorActivated");
        Assert.Equal("203.0.113.7", newAudit.IpAddress);
        Assert.Equal("Firefox/141", newAudit.UserAgent);
    }

    // ---------- Round-trip del modelo 2FA (cifra del VO + hijos) ----------

    /// <summary>
    /// Enrolamiento → confirmación → códigos → challenge persistidos; la recarga SIN Include no
    /// hidrata las colecciones (ARCH-01 §4.2) y la recarga CON Include muestra el estado íntegro,
    /// incluida la cifra real del VO (nunca el placeholder "[PROTECTED]").
    /// </summary>
    [Fact]
    public async Task Migration_TwoFactorRoundTrip_PersistsSecretAndChildren_WithSelectiveLoading()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var setup = CreateContext(connection, NullTenantContext.Instance);
        await setup.Database.MigrateAsync();

        const string encryptedCipher = "cipher-aesgcm-nonce-ciphertext-tag-base64";

        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var clock = new TestClock();
            var user = User.Create(
                Email.Create("2fa-roundtrip@fixedfy.test").Value,
                PasswordHash.CreateFromHash("hash"),
                clock).Value;

            Assert.True(user.BeginTwoFactorEnrollment(TwoFactorSecret.Create(encryptedCipher).Value, clock).IsSuccess);
            Assert.True(user.ConfirmTwoFactor(clock).IsSuccess);
            Assert.True(user.ReplaceRecoveryCodes(["hash-code-1", "hash-code-2", "hash-code-3"], clock).IsSuccess);
            Assert.True(user.IssueTwoFactorChallenge("challenge-token-hash", TimeSpan.FromMinutes(5), clock).IsSuccess);

            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        // Recarga selectiva (el camino del login): sin Include las colecciones NO se hidratan.
        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var user = await db.Users.SingleAsync(user => (string)user.Email == "2fa-roundtrip@fixedfy.test");

            Assert.True(user.TwoFactorEnabled);
            Assert.NotNull(user.TwoFactorConfirmedAt);
            Assert.Equal(encryptedCipher, user.TwoFactorSecret!.Value);
            Assert.Equal("[PROTECTED]", user.TwoFactorSecret.ToString());
            Assert.False(user.IsAnonymized);

            Assert.False(db.Entry(user).Navigation("TwoFactorChallenges").IsLoaded);
            Assert.False(db.Entry(user).Navigation("RecoveryCodes").IsLoaded);
        }

        // Recarga con Include: los hijos persisten íntegros.
        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var user = await db.Users
                .Include(user => user.TwoFactorChallenges)
                .Include(user => user.RecoveryCodes)
                .SingleAsync(user => (string)user.Email == "2fa-roundtrip@fixedfy.test");

            var challenge = Assert.Single(user.TwoFactorChallenges);
            Assert.Equal("challenge-token-hash", challenge.TokenHash);
            Assert.Equal(0, challenge.FailedCount);
            Assert.False(challenge.IsLocked);

            Assert.Equal(3, user.RecoveryCodes.Count);
            Assert.All(user.RecoveryCodes, code => Assert.False(code.IsUsed));
            Assert.Equal(3, user.RemainingRecoveryCodes);
        }
    }

    // ---------- Delete-orphan (reglas §6-1 y §6-4) ----------

    /// <summary>Consumir el challenge lo elimina de la colección y EF borra la fila huérfana; el
    /// reemplazo en bloque de códigos elimina el bloque anterior (mismo patrón).</summary>
    [Fact]
    public async Task Migration_ChallengeConsumption_AndCodeReplacement_DeleteOrphanRows()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var setup = CreateContext(connection, NullTenantContext.Instance);
        await setup.Database.MigrateAsync();

        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var clock = new TestClock();
            var user = CreateTwoFactorUser(clock, "orphan@fixedfy.test");
            Assert.True(user.ReplaceRecoveryCodes(["old-1", "old-2"], clock).IsSuccess);
            Assert.True(user.IssueTwoFactorChallenge("hash-old", TimeSpan.FromMinutes(5), clock).IsSuccess);

            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var user = await db.Users
                .Include(user => user.TwoFactorChallenges)
                .Include(user => user.RecoveryCodes)
                .SingleAsync(user => (string)user.Email == "orphan@fixedfy.test");

            Assert.True(user.ConsumeTwoFactorChallenge(new TestClock()).IsSuccess);
            Assert.True(user.ReplaceRecoveryCodes(["new-1", "new-2"], new TestClock()).IsSuccess);
            await db.SaveChangesAsync();

            // El challenge huérfano salió de la tabla y el bloque de códigos quedó reemplazado.
            Assert.Equal(0, await db.Set<TwoFactorChallenge>().CountAsync());
            Assert.Equal(2, await db.Set<RecoveryCode>().CountAsync());
        }
    }

    // ---------- Restricción única del hash del challenge (regla §6-1) ----------

    /// <summary>La carrera de dos challenges con el mismo hash la arbitra el índice único de BD.</summary>
    [Fact]
    public async Task Migration_DuplicateChallengeTokenHash_IsRejectedBySchema()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var setup = CreateContext(connection, NullTenantContext.Instance);
        await setup.Database.MigrateAsync();

        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var user = CreateTwoFactorUser(new TestClock(), "challenge-a@fixedfy.test");
            Assert.True(user.IssueTwoFactorChallenge("same-token-hash", TimeSpan.FromMinutes(5), new TestClock()).IsSuccess);
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        await using var second = CreateContext(connection, NullTenantContext.Instance);
        var other = CreateTwoFactorUser(new TestClock(), "challenge-b@fixedfy.test");
        Assert.True(other.IssueTwoFactorChallenge("same-token-hash", TimeSpan.FromMinutes(5), new TestClock()).IsSuccess);
        second.Users.Add(other);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    // ---------- S-05: consumo atómico del código de recuperación ----------

    /// <summary>
    /// Dos consumidores del MISMO código (el escenario de dos verify paralelos): el primero
    /// persiste y el segundo no afecta filas ⇒ <c>DbUpdateConcurrencyException</c>. La mecánica
    /// es el token de concurrencia de EF (UPDATE … WHERE UsedAt IS NULL), idéntica en todos los
    /// motores; su ejecución real en Postgres/SQL Server queda para CI (no requiere escenario
    /// dual adicional: el predicado lo emite el proveedor).
    /// </summary>
    [Fact]
    public async Task RecoveryCode_UsedAtConcurrencyToken_SecondConsumerThrows()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var setup = CreateContext(connection, NullTenantContext.Instance);
        await setup.Database.MigrateAsync();

        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var user = CreateTwoFactorUser(new TestClock(), "recovery@fixedfy.test");
            Assert.True(user.ReplaceRecoveryCodes(["code-hash-a", "code-hash-b"], new TestClock()).IsSuccess);
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        await using var first = CreateContext(connection, NullTenantContext.Instance);
        await using var second = CreateContext(connection, NullTenantContext.Instance);

        var userFirst = await first.Users
            .Include(user => user.RecoveryCodes)
            .SingleAsync(user => (string)user.Email == "recovery@fixedfy.test");
        var userSecond = await second.Users
            .Include(user => user.RecoveryCodes)
            .SingleAsync(user => (string)user.Email == "recovery@fixedfy.test");

        Assert.True(userFirst.ConsumeRecoveryCode("code-hash-a", new TestClock()).IsSuccess);
        await first.SaveChangesAsync();

        Assert.True(userSecond.ConsumeRecoveryCode("code-hash-a", new TestClock()).IsSuccess);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    // ---------- H-06: incremento atómico de FailedCount del challenge ----------

    /// <summary>
    /// Dos fallos de verify PARALELOS sobre el mismo challenge: el primero persiste, el segundo
    /// choca con el token de concurrencia de <c>FailedCount</c> (sin columna de versión extra).
    /// </summary>
    [Fact]
    public async Task TwoFactorChallenge_FailedCountConcurrencyToken_SecondFailureThrows()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var setup = CreateContext(connection, NullTenantContext.Instance);
        await setup.Database.MigrateAsync();

        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            var user = CreateTwoFactorUser(new TestClock(), "failed-count@fixedfy.test");
            Assert.True(user.IssueTwoFactorChallenge("locked-token-hash", TimeSpan.FromMinutes(5), new TestClock()).IsSuccess);
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        await using var first = CreateContext(connection, NullTenantContext.Instance);
        await using var second = CreateContext(connection, NullTenantContext.Instance);

        var userFirst = await first.Users
            .Include(user => user.TwoFactorChallenges)
            .SingleAsync(user => (string)user.Email == "failed-count@fixedfy.test");
        var userSecond = await second.Users
            .Include(user => user.TwoFactorChallenges)
            .SingleAsync(user => (string)user.Email == "failed-count@fixedfy.test");

        Assert.True(userFirst.RecordTwoFactorChallengeFailure(new TestClock()).IsSuccess);
        await first.SaveChangesAsync();

        Assert.True(userSecond.RecordTwoFactorChallengeFailure(new TestClock()).IsSuccess);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    // ---------- Reversibilidad ----------

    /// <summary>Down retira tablas/columnas nuevas y el re-Up deja el modelo de nuevo aplicable.</summary>
    [Fact]
    public async Task Migration_Down_IsReversible_AndReUpWorks()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var setup = CreateContext(connection, NullTenantContext.Instance);
        await setup.Database.MigrateAsync();

        await using (var db = CreateContext(connection, NullTenantContext.Instance))
        {
            db.Users.Add(CreateTwoFactorUser(new TestClock(), "reversible@fixedfy.test"));
            await db.SaveChangesAsync();
        }

        await using (var down = CreateContext(connection, NullTenantContext.Instance))
        {
            await down.Database.GetService<IMigrator>().MigrateAsync(Pre004TargetMigration);
        }

        await using (var reUp = CreateContext(connection, NullTenantContext.Instance))
        {
            await reUp.Database.MigrateAsync();

            // El esquema vuelve a ser aplicable: el estado previo (002/003) sobrevive.
            Assert.Equal(1, await reUp.Users.CountAsync());
        }
    }

    // ---------- helpers ----------

    /// <summary>Usuario enrolado y confirmado (2FA activo), construido SIEMPRE por la raíz.</summary>
    private static User CreateTwoFactorUser(IDateTimeProvider clock, string email)
    {
        var user = User.Create(
            Email.Create(email).Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        Assert.True(user.BeginTwoFactorEnrollment(TwoFactorSecret.Create("cipher-opaca").Value, clock).IsSuccess);
        Assert.True(user.ConfirmTwoFactor(clock).IsSuccess);

        return user;
    }

    private static FixedfyDbContext CreateContext(SqliteConnection connection, Fixedfy.Application.Ports.ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<FixedfyDbContext>()
            .UseSqlite(connection)
            .Options;

        return new FixedfyDbContext(options, tenantContext);
    }

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class TestTenantContext(Guid? tenantId) : Fixedfy.Application.Ports.ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
