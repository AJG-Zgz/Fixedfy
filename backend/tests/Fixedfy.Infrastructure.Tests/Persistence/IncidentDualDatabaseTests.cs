using Fixedfy.Application.Ports;
using Fixedfy.Application.Ticketing.Ports;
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
/// Tarea 006/T3 dual-BD (AGENTS §4: Postgres + SQL Server): la migración aditiva
/// <c>AddIncidents</c>, el índice único <c>(OrganizationId, Reference)</c> con su traducción a
/// <see cref="ReferenceConflictException"/> y el CONTADOR ATÓMICO bajo concurrencia (creaciones
/// paralelas → referencias consecutivas sin duplicados ni pérdidas), contra los DOS motores
/// REALES (service containers de CI, sin Testcontainers). Mismo patrón de
/// <c>TaxonomyDualDatabaseTests</c> (spec 005): cadena del entorno
/// (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> / <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>)
/// con SOLO el nombre de base de datos sustituido por una BD efímera
/// <c>fixedfy_incidents_&lt;guid&gt;</c>; <c>MigrateAsync()</c> al crear y
/// <c>EnsureDeletedAsync()</c> al liberar. Sin las variables el test falla con mensaje claro:
/// excluir en local con <c>--filter "Requires!=docker"</c>.
/// </summary>
public sealed class IncidentDualDatabaseTests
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
        var tenant = Guid.NewGuid();

        // Flujo con contexto de tenant RESUELTO (la realidad de Api: el tenant SIEMPRE del JWT,
        // AGENTS §15): el filtro global del ExecuteUpdate exige esta coincidencia.
        await using (var context = database.CreateContext(new TestTenantContext(tenant)))
        {
            var repository = new EfIncidentRepository(context);
            var counter = new EfReferenceCounter(context);
            var organization = OrganizationId.From(tenant);

            var reserved = await counter.TryIncrementAsync(organization);
            Assert.Equal(1, reserved);

            var incident = CreateIncident(
                tenant,
                Reference.Next(reserved!.Value - 1).Value.Value,
                "Impresora atascada");
            await repository.AddAsync(incident);
            await repository.SaveChangesAsync();
        }

        await using (var context = database.CreateContext(new TestTenantContext(tenant)))
        {
            var loaded = await context.Incidents.SingleAsync();
            Assert.Equal("INC-000001", loaded.Reference.Value);
            Assert.Equal("Impresora atascada", loaded.Title.Value);
            Assert.Equal("Open", loaded.Status.Value);
            Assert.Equal(1, (await context.ReferenceCounters.SingleAsync()).LastNumber);
        }
    }

    // ---------- Índice único + traducción (D1, regla 2) ----------

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DuplicateReference_IsRejectedAndTranslatedPerEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenant = Guid.NewGuid();

        // Contexto de tenant RESUELTO (misma condición del flujo real, ver Migration test).
        await using var db = database.CreateContext(new TestTenantContext(tenant));
        var repository = new EfIncidentRepository(db);
        var counter = new EfReferenceCounter(db);
        var organization = OrganizationId.From(tenant);

        var reserved = await counter.TryIncrementAsync(organization);
        await repository.AddAsync(CreateIncident(tenant, Reference.Next(reserved!.Value - 1).Value.Value, "Primera"));
        await repository.SaveChangesAsync();

        // La MISMA referencia en el MISMO tenant: el índice único REAL del motor la rechaza y el
        // repositorio la traduce (jamás un 500 crudo). La transacción completa se deshace.
        var secondReserved = await counter.TryIncrementAsync(organization);
        Assert.Equal(2, secondReserved);
        await repository.AddAsync(CreateIncident(tenant, "INC-000001", "Copia de la carrera"));

        var exception = await Assert.ThrowsAsync<ReferenceConflictException>(
            () => repository.SaveChangesAsync());
        Assert.NotNull(exception.InnerException);

        // El incremento del contador se deshizo con la transacción (atomicidad D1).
        Assert.Equal(1, await counter.GetLastNumberAsync(organization));
        Assert.Equal(0, db.ChangeTracker.Entries().Count(entry => entry.State == EntityState.Added));
    }

    // ---------- Contador atómico bajo concurrencia (US-1, D1) ----------

    /// <summary>
    /// Ocho creaciones PARALELAS (una por tarea, cada una con su propio
    /// <c>DbContext</c>/conexión — la misma carrera de Application al crear) sobre un tenant SIN
    /// contador inicializado: todas deben terminar con referencias ÚNICAS y CONSECUTIVAS
    /// (<c>INC-000001</c>…<c>INC-000008</c>), sin duplicados ni números perdidos, y el contador
    /// debe terminar exactamente en 8. Serialización por candado de fila del UPDATE atómico
    /// (Postgres/SQL Server) + índice único como defensa final.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task ReferenceCounter_UnderConcurrentCreations_ProducesConsecutiveReferences(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenant = Guid.NewGuid();

        const int parallelCreations = 8;
        var created = await Task.WhenAll(Enumerable
            .Range(0, parallelCreations)
            .Select(_ => CreateIncidentConcurrentlyAsync(database, tenant)));

        Assert.All(created, Assert.NotNull);

        // Referencias únicas y exactamente la secuencia INC-000001..INC-000008.
        var references = created.Select(incident => incident!.Reference.Value).ToHashSet();
        Assert.Equal(parallelCreations, references.Count);
        var expected = Enumerable
            .Range(1, parallelCreations)
            .Select(number => $"INC-{number:D6}")
            .ToHashSet();
        Assert.Equal(expected, references);

        // Estado final: 8 incidencias del tenant y contador exacto (ni más ni menos).
        await using var verify = database.CreateContext(new TestTenantContext(tenant));
        Assert.Equal(parallelCreations, await verify.Incidents.CountAsync());
        Assert.Equal(parallelCreations, (await verify.ReferenceCounters.SingleAsync()).LastNumber);
    }

    /// <summary>
    /// Reproduce el bucle de creación de Application (T2) contra los servicios reales de T3:
    /// incremento atómico → <see cref="Reference.Next"/> → <see cref="Incident.Create"/> →
    /// staging → commit único, con el MISMO presupuesto de reintentos (3, compartido entre el
    /// conflicto del contador y el del índice único).
    /// </summary>
    private static async Task<Fixedfy.Domain.Ticketing.Incident?> CreateIncidentConcurrentlyAsync(
        DualDatabase database,
        Guid tenant)
    {
        await using var context = database.CreateContext(new TestTenantContext(tenant));
        var repository = new EfIncidentRepository(context);
        var counter = new EfReferenceCounter(context);
        var organization = OrganizationId.From(tenant);

        for (var attempt = 1; attempt <= ApplicationAttempts; attempt++)
        {
            var reserved = await counter.TryIncrementAsync(organization);
            if (reserved is null)
            {
                continue; // conflicto de concurrencia del contador: reintento releyendo
            }

            var next = Reference.Next(reserved.Value - 1);
            if (next.IsFailure)
            {
                return null; // contador corrupto (Reference.*) — señal de bug
            }

            var createResult = Incident.Create(
                organization,
                next.Value.Value,
                "Incidencia concurrente",
                "Descripción de la creación paralela.",
                CategoryId.From(Guid.NewGuid()),
                PriorityId.From(Guid.NewGuid()),
                ActorId.From(Guid.NewGuid()),
                Clock);
            if (createResult.IsFailure)
            {
                return null;
            }

            await repository.AddAsync(createResult.Value);
            try
            {
                await repository.SaveChangesAsync();
            }
            catch (ReferenceConflictException)
            {
                // Carrera del índice único: la transacción completa (incluido el incremento) se
                // deshizo; reintento con un NUEVO número.
                continue;
            }

            return createResult.Value;
        }

        return null; // agotados los intentos (el test lo reporta como fallo)
    }

    /// <summary>Presupuesto del caso de uso (T2: 3 intentos TOTALES, shared con el índice único).</summary>
    private const int ApplicationAttempts = 3;

    /// <summary>Reloj sin estado de producción (patrón de 005: instancia nueva, sin DI en el test).</summary>
    private static readonly SystemDateTimeProvider Clock = new();

    private static Fixedfy.Domain.Ticketing.Incident CreateIncident(Guid tenant, string reference, string title)
        => Incident.Create(
            OrganizationId.From(tenant),
            reference,
            title,
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(Guid.NewGuid()),
            Clock).Value;

    // ---------- helpers ----------

    /// <summary>
    /// BD efímera por ejecución sobre el motor real (patrón de
    /// <c>TaxonomyDualDatabaseTests</c>).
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

            var databaseName = "fixedfy_incidents_" + Guid.NewGuid().ToString("N");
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
