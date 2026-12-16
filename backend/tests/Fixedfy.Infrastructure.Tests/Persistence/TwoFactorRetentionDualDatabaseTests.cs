using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 004/DB-01 dual-BD (AGENTS §4: Postgres + SQL Server reales, service containers de CI,
/// sin Testcontainers): la migración aditiva <c>AddTwoFactorAndRetention</c> y el backfill S-04
/// del reloj de retención contra los DOS motores, la restricción única del hash del challenge y
/// el round-trip del modelo 2FA (cifra del VO <c>TwoFactorSecret</c>, hijos, carga selectiva).
/// Mismo patrón de <see cref="TenancySchemaDualDatabaseTests"/>: cadena del entorno
/// (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> / <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>)
/// con una BD efímera <c>fixedfy_twofactor_&lt;guid&gt;</c>; sin las variables el test falla con
/// mensaje claro (excluir en local con <c>--filter "Requires!=docker"</c>).
/// </summary>
public sealed class TwoFactorRetentionDualDatabaseTests
{
    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    /// <summary>Última migración PRE-004: las BD del backfill arrancan en este punto.</summary>
    private const string Pre004TargetMigration = "20261210131449_RemoveUserTenantId";

    // ---------- Migración + backfill S-04 en motores reales ----------

    /// <summary>
    /// BD pre-004 con memberships Deactivated y Active: la migración fija
    /// <c>DeactivatedAt</c> de las desactivadas al MISMO instante del despliegue y deja NULL la
    /// activa (S-04); el histórico de auditoría queda con metadatos de red NULL (S-02).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_AppliesOnRealEngine_AndBackfillsDeactivatedMemberships(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        Guid organizationId;
        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var connection = db.Database.GetDbConnection();
            await connection.OpenAsync();

            organizationId = Guid.NewGuid();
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
        }

        var deploymentStart = DateTimeOffset.UtcNow;
        await database.MigrateToLatestAsync();
        var deploymentEnd = DateTimeOffset.UtcNow;

        await using var readContext = database.CreateContext(new TestTenantContext(organizationId));
        var memberships = await readContext.Memberships.ToListAsync();

        Assert.Equal(3, memberships.Count);

        var deactivated = memberships
            .Where(membership => membership.Status.Value == MembershipStatus.Deactivated.Value)
            .ToList();
        Assert.Equal(2, deactivated.Count);
        Assert.All(deactivated, membership => Assert.NotNull(membership.DeactivatedAt));

        // Capturado UNA vez: ambas filas comparten el MISMO instante (no now() por fila).
        Assert.Equal(deactivated[0].DeactivatedAt, deactivated[1].DeactivatedAt);
        Assert.InRange(
            deactivated[0].DeactivatedAt!.Value,
            deploymentStart.AddSeconds(-5),
            deploymentEnd.AddSeconds(5));

        var active = memberships.Single(membership => membership.Status.Value == MembershipStatus.Active.Value);
        Assert.Null(active.DeactivatedAt);

        var historicAudit = await readContext.AuditLogs.SingleAsync(log => log.Action == "LoginFailed");
        Assert.Null(historicAudit.IpAddress);
        Assert.Null(historicAudit.UserAgent);
    }

    // ---------- Restricción única del hash del challenge (regla §6-1) ----------

    /// <summary>La carrera de dos challenges con el mismo hash la arbitra el índice único real.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_DuplicateChallengeTokenHash_IsRejectedBySchema(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await database.MigrateToLatestAsync();

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var user = TwoFactorTestUsers.CreateEnrolledAndConfirmed(clock, "challenge-a@fixedfy.test");
            Assert.True(user.IssueTwoFactorChallenge("same-token-hash", TimeSpan.FromMinutes(5), clock).IsSuccess);
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var other = TwoFactorTestUsers.CreateEnrolledAndConfirmed(clock, "challenge-b@fixedfy.test");
            Assert.True(other.IssueTwoFactorChallenge("same-token-hash", TimeSpan.FromMinutes(5), clock).IsSuccess);
            db.Users.Add(other);

            await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    // ---------- Round-trip del modelo 2FA en motores reales ----------

    /// <summary>Enrolamiento → confirmación → códigos → challenge persistidos y recargados con
    /// estado íntegro (incluida la cifra real del VO); la recarga sin Include no hidrata las
    /// colecciones (ARCH-01 §4.2).</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_TwoFactorRoundTrip_PersistsSecretAndChildren(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        await database.MigrateToLatestAsync();

        // BE-05/T6 (hallazgo de la primera ejecución dual REAL): la constante debe ser la MISMA
        // que fabrica el helper de dominio (TwoFactorTestUsers usa "cipher-opaca"); el objetivo
        // del test es el ROUND-TRIP del VO por el converter del motor, no el valor concreto.
        const string encryptedCipher = "cipher-opaca";

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var user = TwoFactorTestUsers.CreateEnrolledAndConfirmed(clock, "roundtrip@fixedfy.test");
            Assert.True(user.ReplaceRecoveryCodes(["hash-code-1", "hash-code-2"], clock).IsSuccess);
            Assert.True(user.IssueTwoFactorChallenge("challenge-token-hash", TimeSpan.FromMinutes(5), clock).IsSuccess);
            Assert.Equal(encryptedCipher, user.TwoFactorSecret!.Value);

            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        // Recarga selectiva (camino del login): sin Include las colecciones NO se hidratan.
        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var user = await db.Users.SingleAsync(user => (string)user.Email == "roundtrip@fixedfy.test");

            Assert.True(user.TwoFactorEnabled);
            Assert.NotNull(user.TwoFactorConfirmedAt);
            Assert.Equal(encryptedCipher, user.TwoFactorSecret!.Value);
            Assert.Equal("[PROTECTED]", user.TwoFactorSecret.ToString());

            Assert.False(db.Entry(user).Navigation("TwoFactorChallenges").IsLoaded);
            Assert.False(db.Entry(user).Navigation("RecoveryCodes").IsLoaded);
        }

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var user = await db.Users
                .Include(user => user.TwoFactorChallenges)
                .Include(user => user.RecoveryCodes)
                .SingleAsync(user => (string)user.Email == "roundtrip@fixedfy.test");

            var challenge = Assert.Single(user.TwoFactorChallenges);
            Assert.Equal("challenge-token-hash", challenge.TokenHash);
            Assert.Equal(0, challenge.FailedCount);

            Assert.Equal(2, user.RecoveryCodes.Count);
            Assert.All(user.RecoveryCodes, code => Assert.False(code.IsUsed));
        }
    }

    // ---------- base de datos efímera (patrón TenancySchemaDualDatabaseTests) ----------

    private sealed class DualDatabase : IAsyncDisposable
    {
        private const string Pre004DatabasePrefix = "fixedfy_twofactor_";

        private readonly DbContextOptions<FixedfyDbContext> _options;
        private readonly ServiceProvider _provider;

        private DualDatabase(DbContextOptions<FixedfyDbContext> options, ServiceProvider provider)
        {
            _options = options;
            _provider = provider;
        }

        /// <summary>Crea la BD efímera y aplica las migraciones HASTA la última pre-004.</summary>
        public static async Task<DualDatabase> CreateAsync(string provider, string connectionVariable)
        {
            var configuredConnectionString = Environment.GetEnvironmentVariable(connectionVariable);
            if (string.IsNullOrWhiteSpace(configuredConnectionString))
            {
                throw new InvalidOperationException(
                    $"Prueba pendiente: requiere un {provider} alcanzable y {connectionVariable} definida " +
                    "(service containers de CI). Excluir con --filter \"Requires!=docker\".");
            }

            var databaseName = Pre004DatabasePrefix + Guid.NewGuid().ToString("N");
            var connectionString = WithDatabaseName(provider, configuredConnectionString, databaseName);

            var optionsBuilder = new DbContextOptionsBuilder<FixedfyDbContext>();
            if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
            {
                optionsBuilder.UseNpgsql(connectionString);
            }
            else if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                optionsBuilder.UseSqlServer(connectionString);
            }
            else
            {
                throw new InvalidOperationException($"Proveedor de pruebas no soportado: '{provider}'.");
            }

            var options = optionsBuilder.Options;

            var services = new ServiceCollection();
            services.AddSingleton<Fixedfy.Domain.Identity.IPasswordHasher>(new Argon2PasswordHasher(
                Options.Create(new Argon2Options { MemoryKb = 8192, Iterations = 2, Parallelism = 1 })));
            var clock = new SystemDateTimeProvider();
            services.AddSingleton<IDateTimeProvider>(clock);
            services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(clock);
            services.AddSingleton<ITenantContext>(NullTenantContext.Instance);
            services.AddDbContext<FixedfyDbContext>(dbOptions =>
            {
                if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
                {
                    dbOptions.UseNpgsql(connectionString);
                }
                else
                {
                    dbOptions.UseSqlServer(connectionString);
                }
            });
            var sp = services.BuildServiceProvider();

            var database = new DualDatabase(options, sp);

            try
            {
                await database.MigrateAsync(Pre004TargetMigration);
            }
            catch
            {
                // Limpieza best-effort si la migración falló: el error original es el relevante.
                await DeleteDatabaseQuietlyAsync(database);
                await database.DisposeAsync();
                throw;
            }

            return database;
        }

        /// <summary>Completa la migración hasta la última versión (la ola 004).</summary>
        public Task MigrateToLatestAsync() => MigrateAsync(null);

        private async Task MigrateAsync(string? targetMigration)
        {
            using var scope = CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            await dbContext.Database.GetService<IMigrator>().MigrateAsync(targetMigration);
        }

        /// <summary>
        /// Contexto de verificación con el <see cref="ITenantContext"/> elegido por el test: el
        /// filtro global está enraizado en la instancia (mismo modelo cacheado).
        /// </summary>
        public FixedfyDbContext CreateContext(ITenantContext tenantContext)
            => new(_options, tenantContext);

        public IServiceScope CreateScope() => _provider.CreateScope();

        private static string WithDatabaseName(string provider, string connectionString, string databaseName)
        {
            if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
            {
                return new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName }
                    .ConnectionString;
            }

            if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                return new SqlConnectionStringBuilder(connectionString) { InitialCatalog = databaseName }
                    .ConnectionString;
            }

            throw new InvalidOperationException($"Proveedor de pruebas no soportado: '{provider}'.");
        }

        private static async Task DeleteDatabaseQuietlyAsync(DualDatabase database)
        {
            try
            {
                using var scope = database.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.EnsureDeletedAsync();
            }
            catch (Exception)
            {
                // Best effort: el service container es efímero y el fallo original manda.
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                using var scope = CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.EnsureDeletedAsync();
            }
            finally
            {
                await _provider.DisposeAsync();
            }
        }
    }

    private sealed class TestTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
