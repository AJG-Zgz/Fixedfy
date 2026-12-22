using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 003/DB-01 dual-BD (AGENTS §4: Postgres + SQL Server): la MISMA batería de la migración
/// <c>AddTenancySchema</c>, los índices únicos globales, el filtro global sobre
/// <see cref="Membership"/> y el seed idempotente, contra los DOS motores REALES (service
/// containers de CI, sin Testcontainers). A nivel de <see cref="FixedfyDbContext"/> (sin Api).
/// </summary>
/// <remarks>
/// <para>
/// Mismo patrón de <c>AuthEndpointsDualDatabaseTests</c> (Fixedfy.Api.Tests): la cadena del
/// entorno (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> /
/// <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>) con SOLO el nombre de base de datos sustituido
/// por una BD efímera <c>fixedfy_tenancy_&lt;guid&gt;</c>; <c>MigrateAsync()</c> al crear y
/// <c>EnsureDeletedAsync()</c> al liberar. Sin las variables el test falla con mensaje claro:
/// excluir en local con <c>--filter "Requires!=docker"</c>.
/// </para>
/// <para>
/// El hash Argon2 usa parámetros rápidos de prueba (igual que la suite dual de Api) porque el
/// seed hashea la contraseña del admin una vez por BD.
/// </para>
/// </remarks>
public sealed class TenancySchemaDualDatabaseTests
{
    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    /// <summary>Id estable de la organización del seed (lo fija DevSeedRunner al provisionar).</summary>
    private static readonly Guid SeedTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // ---------- Migración en motor real (DB-001: sin seed de datos) ----------

    /// <summary>
    /// La migración se aplica en el motor real y <b>NO siembra datos</b> (DB-001, spec 017): BD
    /// fresh migrada ⇒ cero organizaciones (el tenant de desarrollo lo crea DevSeedRunner).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_AppliesOnRealEngine_LeavesZeroOrganizationsOnFreshDatabase(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        using var scope = database.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        Assert.Equal(0, await db.Organizations.CountAsync());
        Assert.Equal(0, await db.Memberships.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Restricciones únicas (F-01/F-05), árbitro real del esquema ----------

    /// <summary>F-05: el índice único de slug rechaza el duplicado en el motor real.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DuplicateSlug_IsRejectedBySchema(string provider, string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        using var scope = database.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var organization = Organization.Provision(
            "Primera Org",
            DevSeedData.TenantSlug,
            null,
            clock).Value;
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        // MISMO slug: la restricción lo rechaza en el esquema.
        db.Organizations.Add(Organization.Provision(
            "Otra Org",
            DevSeedData.TenantSlug,
            null,
            clock).Value);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>F-01: el índice único de UserId rechaza la segunda membership del usuario.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DuplicateMembershipUserId_IsRejectedBySchema(string provider, string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var user = User.Create(
                Email.Create("dup-membership@fixedfy.test").Value,
                PasswordHash.CreateFromHash("hash"),
                clock).Value;

            var organization = Organization.Provision("Primera Org", "primera-org", null, clock).Value;
            Assert.True(organization.AddMembership(
                user.Id,
                Role.TenantAdmin,
                MembershipStatus.Active,
                passwordChangeRequired: false,
                clock).IsSuccess);

            db.Users.Add(user);
            db.Organizations.Add(organization);
            await db.SaveChangesAsync();
        }

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var user = await db.Users.SingleAsync();
            var otherOrganization = Organization.Provision("Otra Org", "otra-org", null, clock).Value;
            Assert.True(otherOrganization.AddMembership(
                user.Id,
                Role.Agent,
                MembershipStatus.Active,
                passwordChangeRequired: false,
                clock).IsSuccess);

            db.Organizations.Add(otherOrganization);

            await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    // ---------- Filtro global sobre Membership (aislamiento A-no-ve-B) ----------

    /// <summary>
    /// Con tenant del contexto solo se ven las memberships de ESA organización; sin contexto
    /// resuelto el filtro pliega a falso (cero filas, nunca "todas").
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Membership_GlobalFilter_IsolatesOrganizations(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        var organizationAId = await CreateOrganizationWithMemberAsync(database, "tenant-a");
        var organizationBId = await CreateOrganizationWithMemberAsync(database, "tenant-b");

        // A solo ve lo suyo.
        await using (var contextA = database.CreateContext(new TestTenantContext(organizationAId)))
        {
            var membershipsOfA = await contextA.Memberships.ToListAsync();
            var membership = Assert.Single(membershipsOfA);
            Assert.Equal(organizationAId, membership.OrganizationId.Value);
        }

        // B tampoco ve a A.
        await using (var contextB = database.CreateContext(new TestTenantContext(organizationBId)))
        {
            var membershipsOfB = await contextB.Memberships.ToListAsync();
            var membership = Assert.Single(membershipsOfB);
            Assert.Equal(organizationBId, membership.OrganizationId.Value);
        }

        // Contexto sin tenant (como el arranque del host): el filtro no devuelve NADA.
        await using (var contextNull = database.CreateContext(NullTenantContext.Instance))
        {
            Assert.Empty(await contextNull.Memberships.ToListAsync());
        }
    }

    // ---------- Seed idempotente (el mismo runner de arranque, contra el motor real) ----------

    /// <summary>
    /// El seed materializa el tenant completo sobre la BD fresh migrada (la organización la crea
    /// AHORA el seed con id estable — DB-001: la migración ya no la inserta) y la segunda ejecución
    /// NO duplica (idempotencia arbitrada por el filtro y los índices).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DevSeedRunner_IsIdempotent_OnRealEngine(string provider, string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        using (var scope = database.CreateScope())
        {
            CreateRunner(scope.ServiceProvider).Run();
        }

        using (var scope = database.CreateScope())
        {
            CreateRunner(scope.ServiceProvider).Run();
        }

        using var scopeCheck = database.CreateScope();
        var db = scopeCheck.ServiceProvider.GetRequiredService<FixedfyDbContext>();

        // La organización del seed NO se duplica y conserva el id estable que fija el runner.
        Assert.Equal(1, await db.Organizations.CountAsync());
        var organization = await db.Organizations.SingleAsync();
        Assert.Equal(SeedTenantId, organization.Id.Value);

        Assert.Equal(1, await db.Users.CountAsync());

        // La membership se lee con el tenant del seed (el filtro también rige las navegaciones).
        await using var contextSeed = database.CreateContext(new TestTenantContext(SeedTenantId));
        var membership = await contextSeed.Memberships.SingleAsync();
        Assert.Equal(organization.Id, membership.OrganizationId);
        Assert.Equal(Role.TenantAdmin.Value, (string)membership.Role);
        Assert.Equal(MembershipStatus.Active.Value, (string)membership.Status);
    }

    // ---------- helpers ----------

    private static DevSeedRunner CreateRunner(IServiceProvider provider)
        => new(
            "Development",
            NullLogger<DevSeedRunner>.Instance,
            provider.GetRequiredService<IServiceScopeFactory>(),
            writeToDatabase: true);

    /// <summary>
    /// Dos organizaciones con una membership cada una, creadas SIEMPRE por la raíz del agregado.
    /// </summary>
    private static async Task<Guid> CreateOrganizationWithMemberAsync(
        DualDatabase database,
        string slug)
    {
        using var scope = database.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var user = User.Create(
            Email.Create($"user-{slug}@fixedfy.test").Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;

        var organization = Organization.Provision("Test Org", slug, null, clock).Value;
        Assert.True(organization.AddMembership(
            user.Id,
            Role.Agent,
            MembershipStatus.Active,
            passwordChangeRequired: false,
            clock).IsSuccess);

        db.Users.Add(user);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        return organization.Id.Value;
    }

    /// <summary>
    /// Base de datos aislada por ejecución: cadena del entorno con el nombre de base de datos
    /// sustituido, migración aplicada al crear y <c>EnsureDeletedAsync</c> al liberar. Un único
    /// <c>ServiceProvider</c> registra el contexto (mismo proveedor que el motor) y las
    /// dependencias del seed; los contextos de verificación se crean directos con el
    /// <c>ITenantContext</c> que el test elige (el filtro está enraizado por instancia).
    /// </summary>
    private sealed class DualDatabase : IAsyncDisposable
    {
        private readonly DbContextOptions<FixedfyDbContext> _options;
        private readonly ServiceProvider _provider;

        private DualDatabase(DbContextOptions<FixedfyDbContext> options, ServiceProvider provider)
        {
            _options = options;
            _provider = provider;
        }

        public static async Task<DualDatabase> CreateAsync(string provider, string connectionVariable)
        {
            var configuredConnectionString = Environment.GetEnvironmentVariable(connectionVariable);
            if (string.IsNullOrWhiteSpace(configuredConnectionString))
            {
                throw new InvalidOperationException(
                    $"Prueba pendiente: requiere un {provider} alcanzable y {connectionVariable} definida " +
                    "(service containers de CI). Excluir con --filter \"Requires!=docker\".");
            }

            var databaseName = "fixedfy_tenancy_" + Guid.NewGuid().ToString("N");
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

            // Composición del seed: reloj, Argon2 rápido y contexto sobre la MISMA BD efímera.
            var services = new ServiceCollection();
            services.AddSingleton<Fixedfy.Domain.Identity.IPasswordHasher>(new Argon2PasswordHasher(
                Options.Create(new Argon2Options { MemoryKb = 8192, Iterations = 2, Parallelism = 1 })));
            var clock = new SystemDateTimeProvider();
            services.AddSingleton<Fixedfy.Application.Ports.IDateTimeProvider>(clock);
            services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(clock);
            // T6: el FixedfyDbContext activado por DI en CreateScope() exige ITenantContext en el
            // contenedor (constructor del contexto). Defecto latente del helper (la batería nunca
            // se había ejecutado: T2 quedó "pendiente de ejecución en CI"); los contextos con
            // tenant explícito los construye cada test con CreateContext(ITenantContext).
            services.AddSingleton<Fixedfy.Application.Ports.ITenantContext>(NullTenantContext.Instance);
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
                using var scope = database.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
                await dbContext.Database.MigrateAsync();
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

        /// <summary>
        /// Contexto de verificación con el <c>ITenantContext</c> elegido por el test: el filtro
        /// global está enraizado en la instancia (mismo modelo cacheado, reevaluación por contexto).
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
