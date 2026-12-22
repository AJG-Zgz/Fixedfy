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
/// T2/D6 (spec 016, hallazgo DB-002/BE-201): criterio estrella D4 contra los DOS motores REALES
/// (service containers de CI, sin Testcontainers) — la escritura cross-tenant se RECHAZA sin
/// persistir NADA, el contexto sin tenant rechaza SIEMPRE toda escritura, y el contador
/// (<c>NextAsync</c> con el parámetro de otra organización) falla SIN crear la fila ajena (el
/// filtro global no gobierna INSERTs: la verificación D4 es la única defensa en escritura).
/// Mismo patrón de <c>IncidentDualDatabaseTests</c>: cadena del entorno
/// (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> / <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>)
/// con SOLO el nombre de base de datos sustituido por una BD efímera
/// <c>fixedfy_tenantwrite_&lt;guid&gt;</c>; <c>MigrateAsync()</c> al crear y
/// <c>EnsureDeletedAsync()</c> al liberar. Sin las variables el test falla con mensaje claro:
/// excluir en local con <c>--filter "Requires!=docker"</c>.
/// </summary>
public sealed class TenantWriteInterceptorDualDatabaseTests
{
    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    // ---------- Escritura cross-tenant rechazada SIN persistir nada (US-2) ----------

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task CrossTenantAdd_IsRejected_AndPreviousStateRemainsIntact(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        // Estado previo legítimo: un incidente del tenant A (flujo real: contador + commit).
        await using (var context = database.CreateContext(new TestTenantContext(tenantA)))
        {
            var counter = new EfReferenceCounter(context);
            var repository = new EfIncidentRepository(context);

            var reserved = await counter.TryIncrementAsync(OrganizationId.From(tenantA));
            await repository.AddAsync(CreateIncident(tenantA, Reference.Next(reserved!.Value - 1).Value.Value, "Incidencia propia de A"));
            await repository.SaveChangesAsync();
        }

        // Intento de escritura cross-tenant: incidente de B estampado en el contexto de A.
        await using (var context = database.CreateContext(new TestTenantContext(tenantA)))
        {
            context.Incidents.Add(CreateIncident(tenantB, "INC-000001", "Incidencia de otro tenant"));

            await Assert.ThrowsAsync<TenantWriteViolationException>(() => context.SaveChangesAsync());
        }

        // Fail-closed: el estado previo queda INTACTO (solo el incidente de A, sin fila ajena).
        await using var verify = database.CreateContext(new TestTenantContext(tenantA));
        Assert.Equal(1, await verify.Incidents.CountAsync());
        Assert.Equal(1, (await verify.ReferenceCounters.SingleAsync()).LastNumber);

        await using var verifyB = database.CreateContext(new TestTenantContext(tenantB));
        Assert.Equal(0, await verifyB.Incidents.CountAsync());
    }

    // ---------- Contexto sin tenant: rechazo SIEMPRE ----------

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task NoTenantContext_RejectsAnyAddedWrite_WithoutPersisting(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenant = Guid.NewGuid();

        await using var context = database.CreateContext(NullTenantContext.Instance);
        context.Incidents.Add(CreateIncident(tenant, "INC-000001", "Incidencia sin contexto"));

        await Assert.ThrowsAsync<TenantWriteViolationException>(() => context.SaveChangesAsync());

        await using var verify = database.CreateContext(new TestTenantContext(tenant));
        Assert.Equal(0, await verify.Incidents.CountAsync());
    }

    // ---------- Contador: NextAsync con la organización de OTRO tenant (DB-002) ----------

    /// <summary>La brecha exacta de DB-002/BE-201: el filtro global pliega el UPDATE del contador
    /// ajeno a «0 filas» y el upsert, SIN la verificación D4, INSERTARÍA la fila del tenant B
    /// (los INSERT no pasan por el filtro). Con la verificación: fallo explícito y cero filas
    /// creadas para B.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Counter_NextWithForeignOrganization_FailsWithoutCreatingForeignRow(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        await using var context = database.CreateContext(new TestTenantContext(tenantA));
        var counter = new EfAssignmentCounter(context);

        // El contexto es del tenant A; el parámetro, de B: fail-closed, sin abrir la ventana.
        await Assert.ThrowsAsync<TenantWriteViolationException>(
            () => counter.NextAsync(tenantB, Guid.NewGuid(), poolCount: 2));

        // NADA se materializó para B (ni para A: la verificación precede a cualquier escritura).
        await using var verify = database.CreateContext(new TestTenantContext(tenantA));
        Assert.Equal(0, await verify.AssignmentCounters.IgnoreQueryFilters().CountAsync());

        // El contador de REFERENCIAS comparte el mismo contrato de coincidencia D4.
        var referenceCounter = new EfReferenceCounter(context);
        await Assert.ThrowsAsync<TenantWriteViolationException>(
            () => referenceCounter.TryIncrementAsync(OrganizationId.From(tenantB)));
        Assert.Equal(0, await verify.ReferenceCounters.IgnoreQueryFilters().CountAsync());
    }

    // ---------- Camino correcto (control): coincidencia contexto↔parámetro persiste ----------

    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task MatchingTenant_CounterAndAdd_PersistNormally(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);
        var tenant = Guid.NewGuid();

        await using (var context = database.CreateContext(new TestTenantContext(tenant)))
        {
            var counter = new EfAssignmentCounter(context);
            Assert.Equal(0, await counter.NextAsync(tenant, Guid.NewGuid(), poolCount: 2));

            var referenceCounter = new EfReferenceCounter(context);
            var reserved = await referenceCounter.TryIncrementAsync(OrganizationId.From(tenant));
            var repository = new EfIncidentRepository(context);
            await repository.AddAsync(CreateIncident(tenant, Reference.Next(reserved!.Value - 1).Value.Value, "Incidencia correcta"));
            await repository.SaveChangesAsync();
        }

        await using var verify = database.CreateContext(new TestTenantContext(tenant));
        Assert.Equal(1, await verify.AssignmentCounters.CountAsync());
        Assert.Equal(1, await verify.Incidents.CountAsync());
        Assert.Equal(1, (await verify.ReferenceCounters.SingleAsync()).LastNumber);
    }

    // ---------- helpers ----------

    private static Fixedfy.Domain.Ticketing.Incident CreateIncident(Guid tenant, string reference, string title)
        => Fixedfy.Domain.Ticketing.Incident.Create(
            OrganizationId.From(tenant),
            reference,
            title,
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(Guid.NewGuid()),
            Clock).Value;

    /// <summary>Reloj sin estado de producción (patrón de 005: instancia nueva, sin DI en el test).</summary>
    private static readonly SystemDateTimeProvider Clock = new();

    /// <summary>
    /// BD efímera por ejecución sobre el motor real (patrón de <c>IncidentDualDatabaseTests</c>),
    /// con el interceptor D4 registrado en las opciones de DI y en las manuales.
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

            var databaseName = "fixedfy_tenantwrite_" + Guid.NewGuid().ToString("N");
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

            // Contextos manuales de verificación CON el criterio D4 (mismo mecanismo que DI).
            var options = optionsBuilder.AddInterceptors(new TenantWriteInterceptor(NullTenantContext.Instance)).Options;

            var services = new ServiceCollection();
            var clock = new SystemDateTimeProvider();
            services.AddSingleton<Fixedfy.Application.Ports.IDateTimeProvider>(clock);
            services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(clock);
            services.AddSingleton<ITenantContext>(NullTenantContext.Instance);
            services.AddDbContext<FixedfyDbContext>((serviceProvider, dbOptions) =>
            {
                if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
                {
                    dbOptions.UseNpgsql(connectionString);
                }
                else
                {
                    dbOptions.UseSqlServer(connectionString);
                }

                dbOptions.AddInterceptors(new TenantWriteInterceptor(
                    serviceProvider.GetRequiredService<ITenantContext>()));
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
        /// global está enraizado por instancia) y con el criterio D4 en sus opciones.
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
