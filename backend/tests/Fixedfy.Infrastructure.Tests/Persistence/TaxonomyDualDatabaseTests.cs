using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 005/T3 dual-BD (AGENTS §4: Postgres + SQL Server): la migración aditiva
/// <c>AddTicketingTaxonomy</c>, el índice único <c>(OrganizationId, NameKey)</c> con su
/// traducción a las excepciones del puerto y el aislamiento de tenant de los repos, contra los
/// DOS motores REALES (service containers de CI, sin Testcontainers). Mismo patrón de
/// <c>TenancySchemaDualDatabaseTests</c>: cadena del entorno
/// (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> / <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>)
/// con SOLO el nombre de base de datos sustituido por una BD efímera
/// <c>fixedfy_taxonomy_&lt;guid&gt;</c>; <c>MigrateAsync()</c> al crear y
/// <c>EnsureDeletedAsync()</c> al liberar. Sin las variables el test falla con mensaje claro:
/// excluir en local con <c>--filter "Requires!=docker"</c>.
/// </summary>
public sealed class TaxonomyDualDatabaseTests
{
    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    // ---------- Migración aditiva en el motor real ----------

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_AppliesOnRealEngine_AndPersistsRoundTrip(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        var tenantA = await EnsureSeedTenantIdAsync(database);

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var category = Category.Create(
                OrganizationId.From(tenantA), "Software", "Incidencias de software", clock).Value;
            var priority = Priority.Create(
                OrganizationId.From(tenantA), "Alta", 3, clock).Value;

            await new EfCategoryRepository(db).AddAsync(category);
            await new EfPriorityRepository(db).AddAsync(priority);
            await db.SaveChangesAsync();
        }

        using (var scope = database.CreateScope())
        {
            await using var context = database.CreateContext(new TestTenantContext(tenantA));
            var repository = new EfCategoryRepository(context);

            var loaded = await context.Categories.SingleAsync();
            Assert.Equal("Software", loaded.Name.Value);
            Assert.Equal("SOFTWARE", loaded.NameKey);
            Assert.Equal("Incidencias de software", loaded.Description!.Value);
            Assert.True(loaded.IsActive);

            var priority = await context.Priorities.SingleAsync();
            Assert.Equal("Alta", priority.Name.Value);
            Assert.Equal(3, priority.SortOrder.Value);

            // Lookup por NameKey a través del repo (contrato T2).
            Assert.NotNull(await repository.GetByNameKeyAsync(OrganizationId.From(tenantA), "SOFTWARE"));
        }
    }

    // ---------- Índice único + traducción (H13, regla 2) ----------

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DuplicateCategoryNameKey_IsRejectedAndTranslatedPerEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenantA = await EnsureSeedTenantIdAsync(database);

        using var scope = database.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();
        var repository = new EfCategoryRepository(db);

        await repository.AddAsync(Category.Create(
            OrganizationId.From(tenantA), "Software", null, clock).Value);
        await repository.SaveChangesAsync();

        // " software " comparte NameKey con "Software" (comparación normalizada, dual-BD).
        await repository.AddAsync(Category.Create(
            OrganizationId.From(tenantA), " software ", null, clock).Value);

        var exception = await Assert.ThrowsAsync<CategoryNameConflictException>(
            () => repository.SaveChangesAsync());
        Assert.NotNull(exception.InnerException);

        // Nada del lote quedó pendiente (transacción con rollback íntegro + desacople): un
        // save limpio no reinserta la víctima de la carrera (US-1 idempotente).
        Assert.Equal(0, db.ChangeTracker.Entries().Count(entry => entry.State == EntityState.Added));
    }

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DuplicatePriorityNameKey_IsRejectedAndTranslatedPerEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenantA = await EnsureSeedTenantIdAsync(database);

        using var scope = database.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();
        var repository = new EfPriorityRepository(db);

        await repository.AddAsync(Priority.Create(
            OrganizationId.From(tenantA), "Media", 2, clock).Value);
        await repository.SaveChangesAsync();

        await repository.AddAsync(Priority.Create(
            OrganizationId.From(tenantA), "MEDIA", 2, clock).Value);

        await Assert.ThrowsAsync<PriorityNameConflictException>(
            () => repository.SaveChangesAsync());
    }

    // ---------- Aislamiento de tenant (AGENTS §3/§15) ----------

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Repository_GlobalFilter_IsolatesOrganizations(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenantA = await EnsureSeedTenantIdAsync(database);
        var tenantB = Guid.NewGuid();

        using (var scope = database.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

            var categoryB = Category.Create(
                OrganizationId.From(tenantB), "Software", null, clock).Value;
            Assert.True(categoryB.Deactivate(clock).IsSuccess);

            await new EfCategoryRepository(db).AddAsync(categoryB);
            await db.SaveChangesAsync();
        }

        // A no ve ni cuenta las entradas de B (el filtro global es la primera barrera; el
        // parámetro org la segunda).
        await using (var contextA = database.CreateContext(new TestTenantContext(tenantA)))
        {
            var repositoryA = new EfCategoryRepository(contextA);

            Assert.Equal(0, await repositoryA.CountAsync(OrganizationId.From(tenantA)));
            Assert.Empty(await repositoryA.ListAsync(OrganizationId.From(tenantA)));
            Assert.Null(await repositoryA.GetByNameKeyAsync(OrganizationId.From(tenantA), "SOFTWARE"));
        }

        // B solo ve lo suyo, incluida la inactiva (US-2).
        await using (var contextB = database.CreateContext(new TestTenantContext(tenantB)))
        {
            var repositoryB = new EfCategoryRepository(contextB);

            Assert.Equal(1, await repositoryB.CountAsync(OrganizationId.From(tenantB)));
            var listed = await repositoryB.ListAsync(OrganizationId.From(tenantB));
            Assert.Single(listed);
            Assert.False(listed[0].IsActive);
            Assert.NotNull(await repositoryB.GetByNameKeyAsync(OrganizationId.From(tenantB), "SOFTWARE"));
        }

        // Contexto sin tenant resuelto (host arrancando): cero filas, nunca "todas".
        await using (var contextNull = database.CreateContext(NullTenantContext.Instance))
        {
            Assert.Empty(await contextNull.Categories.ToListAsync());
            Assert.Empty(await contextNull.Priorities.ToListAsync());
        }
    }

    // ---------- helpers ----------

    /// <summary>
    /// Garantía idempotente del tenant de pruebas con el id ESTABLE del seed dev
    /// (<c>DevSeedData.TenantId</c>): la migración <c>AddTenancySchema</c> ya NO siembra la
    /// organización (DB-001, spec 017), de modo que cada test provisiona su tenant AQUÍ —
    /// patrón de <c>TestTenantSeed</c> (Fixedfy.Api.Tests), replicado sin dependencia entre
    /// proyectos de test. El id se fija sobre la raíz <c>Added</c> (detached, ANTES del alta).
    /// </summary>
    private static async Task<Guid> EnsureSeedTenantIdAsync(DualDatabase database)
    {
        using var scope = database.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixedfyDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<Fixedfy.Domain.Abstractions.IDateTimeProvider>();

        var existing = await db.Organizations
            .FirstOrDefaultAsync(candidate =>
                candidate.Id == Fixedfy.Domain.Identity.ValueObjects.OrganizationId.From(DevSeedData.TenantId));
        if (existing is not null)
        {
            return existing.Id.Value;
        }

        var organization = Organization.Provision(
            DevSeedData.OrganizationName,
            DevSeedData.TenantSlug,
            null,
            clock).Value;
        db.Entry(organization).Property(candidate => candidate.Id).CurrentValue =
            Fixedfy.Domain.Identity.ValueObjects.OrganizationId.From(DevSeedData.TenantId);
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();

        return organization.Id.Value;
    }

    /// <summary>
    /// BD efímera por ejecución sobre el motor real (patrón de
    /// <c>TenancySchemaDualDatabaseTests</c>).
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

            var databaseName = "fixedfy_taxonomy_" + Guid.NewGuid().ToString("N");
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
            var clock = new SystemDateTimeProvider();
            services.AddSingleton<Fixedfy.Application.Ports.IDateTimeProvider>(clock);
            services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(clock);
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
        /// Contexto de verificación con el <c>ITenantContext</c> elegido por el test (el filtro
        /// global está enraizado por instancia).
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
