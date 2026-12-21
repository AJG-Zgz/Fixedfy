using System.Globalization;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Storage;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Storage;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 008/T3 dual-BD (AGENTS §4: Postgres + SQL Server): la migración aditiva
/// <c>AddAttachments</c> (estructura REAL: tabla/columnas/índices/SIN FK — y con la MIGRACIÓN
/// aplicada por <c>MigrateAsync</c> en el motor real: esta es la prueba de la lección 007, el
/// Designer neutro debe aplicar en ambos motores), el roundtrip COMPLETO de un adjunto con
/// <c>LocalFileStorage</c> real (raíz temporal en <c>Path.GetTempPath()</c>: save del contenido
/// → hija vía raíz → save del repo → re-carga → <c>OpenReadAsync</c> byte a byte) y el
/// AISLAMIENTO cross-tenant del lector de descarga (D5: la clave ajena es indistinguible de la
/// inexistente — sin oráculo). Mismo patrón de <c>IncidentLifecycleDualDatabaseTests</c>
/// (spec 007): cadena del entorno (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> /
/// <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>) con SOLO el nombre de base de datos
/// sustituido por una BD efímera <c>fixedfy_attachments_&lt;guid&gt;</c>; <c>MigrateAsync()</c>
/// al crear y <c>EnsureDeletedAsync()</c> al liberar. Sin las variables el test falla con
/// mensaje claro: excluir en local con <c>--filter "Requires!=docker"</c>.
/// </summary>
public sealed class AttachmentDualDatabaseTests
{
    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly DateTimeOffset Base = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    // ---------- 1. Migración aditiva en el motor real (estructura) ----------

    /// <summary>
    /// La migración se aplica en el motor real y deja la estructura EXACTA: tabla
    /// <c>Attachments</c> con las NUEVE columnas no nullable; los tres índices (aislamiento de
    /// la convención, lookup único-tenant del lookup D5 y compuesto de listado US-3); y NINGUNA
    /// FK (integridad lógica, patrón 006/007). Consultas agnósticas sobre
    /// <c>information_schema</c> (y catálogo del motor SOLO para la existencia de índices).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_AppliesOnRealEngine_WithAttachmentsStructure(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        // Tabla nueva de los adjuntos.
        Assert.Equal(1, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'Attachments'"));

        // Las NUEVE columnas, todas NOT NULL (sin backfill: tabla nueva sin datos previos).
        Assert.Equal(9, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.columns " +
            "WHERE table_name = 'Attachments' AND is_nullable = 'NO' " +
            "AND column_name IN ('Id', 'StorageKey', 'FileName', 'ContentType', 'SizeBytes', " +
            "'UploadedBy', 'CreatedAt', 'IncidentId', 'OrganizationId')"));

        // Índices: aislamiento (convención), lookup único-tenant (D5) y listado (US-3).
        Assert.Equal(1, await database.CountIndexAsync(provider, "Attachments", "IX_Attachments_OrganizationId"));
        Assert.Equal(1, await database.CountIndexAsync(provider, "Attachments", "UX_Attachments_OrganizationId_StorageKey"));
        Assert.Equal(1, await database.CountIndexAsync(provider, "Attachments", "IX_Attachments_OrganizationId_IncidentId_CreatedAt"));

        // SIN FK: integridad lógica (jamás cascadas), patrón 006/007.
        Assert.Equal(0, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.table_constraints " +
            "WHERE constraint_type = 'FOREIGN KEY' AND table_name = 'Attachments'"));
    }

    // ---------- 2. Roundtrip completo con LocalFileStorage real ----------

    /// <summary>
    /// El ciclo de la subida/descarga en el MOTOR real (US-1/US-2): contenido determinista
    /// guardado por un <c>LocalFileStorage</c> REAL con raíz temporal (jamás dentro del repo)
    /// → clave opaca del proveedor → hija vía raíz (<c>Incident.AddAttachment</c>) →
    /// <c>SaveChangesAsync</c> del repositorio (estampado de sombras) → re-carga vía
    /// <c>GetAsync</c> (hidratación del campo privado) → <c>OpenReadAsync</c> byte a byte con
    /// el MISMO contenido. <b>Esta prueba ejecuta <c>MigrateAsync</c> del Designer neutro en
    /// SQL Server (lección 007)</b>.
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Attachment_RoundtripWithRealStorage_PersistsAndStreamsContent(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        // Raíz temporal: fuera del árbol del repo; se limpia SIEMPRE al salir del test.
        var storageRoot = Path.Combine(
            Path.GetTempPath(), "fixedfy-attachments-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storageRoot);
        try
        {
            var storage = new LocalFileStorage(
                Options.Create(new LocalFileStorageOptions { RootPath = storageRoot }),
                NullLogger<LocalFileStorage>.Instance);

            var content = BuildDeterministicContent();

            var tenant = await SeedTenantWithIncidentAsync(database);
            var storageKey = await UploadAttachmentAsync(database, storage, BuildDeterministicContent(), tenant);

            // Re-carga por el repositorio: la raíz hidrata `_attachments` (estado persistido).
            await using var verifyContext = database.CreateContext(new TestTenantContext(tenant));
            var reloaded = await new EfIncidentRepository(verifyContext).GetAsync(
                await LoadIncidentIdAsync(database, tenant), TicketingOrganizationId.From(tenant));

            Assert.NotNull(reloaded);
            var attachment = Assert.Single(reloaded!.Attachments);
            Assert.Equal(storageKey, attachment.StorageKey.Value);
            Assert.Equal("informe.pdf", attachment.FileName.Value);
            Assert.Equal(StoredContentType.ApplicationPdf, attachment.ContentType.Value);
            Assert.Equal(content.Length, attachment.SizeBytes);

            // Descarga (D5): lookup tenant-scoped de METADATOS + stream byte a byte.
            var reader = new EfAttachmentReader(verifyContext);
            var download = await reader.FindAsync(tenant, storageKey);
            Assert.NotNull(download);
            Assert.Equal(attachment.Id.Value, download!.AttachmentId);

            var opened = await storage.OpenReadAsync(storageKey);
            Assert.NotNull(opened);
            await using var stream = opened!;

            var downloaded = new MemoryStream();
            await stream.CopyToAsync(downloaded);
            Assert.Equal(content, downloaded.ToArray());
        }
        finally
        {
            // Limpieza incondicional de la raíz temporal (jamás fuera de temp).
            try
            {
                Directory.Delete(storageRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: el motor real y el contenido ya fueron validados.
            }
        }
    }

    // ---------- 3. Aislamiento cross-tenant del lector (D5) ----------

    /// <summary>Dos organizaciones con adjuntos reales: la clave de B es indistinguible de una
    /// inexistente PARA A (404 uniforme sin oráculo); el dueño la resuelve por índice.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Reader_CrossTenantKey_ReturnsNull_WithoutOracle(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        var tenantA = await SeedTenantWithIncidentAsync(database, "org-a");
        var tenantB = await SeedTenantWithIncidentAsync(database, "org-b");
        var keyOfB = await UploadDeterministicAttachmentAsync(database, tenantB);

        await using var contextA = database.CreateContext(new TestTenantContext(tenantA));
        Assert.Null(await new EfAttachmentReader(contextA).FindAsync(tenantA, keyOfB));

        await using var contextB = database.CreateContext(new TestTenantContext(tenantB));
        Assert.NotNull(await new EfAttachmentReader(contextB).FindAsync(tenantB, keyOfB));
    }

    // ---------- helpers: flujo de adjuntos ----------

    /// <summary>Contenido determinista (256 bytes con firma PDF-like) para el roundtrip.</summary>
    private static byte[] BuildDeterministicContent()
    {
        var content = new byte[256];
        content[0] = (byte)'%';
        content[1] = (byte)'P';
        content[2] = (byte)'D';
        content[3] = (byte)'F';
        for (var i = 4; i < content.Length; i++)
        {
            content[i] = (byte)(i % 251);
        }

        return content;
    }

    private static async Task<string> UploadDeterministicAttachmentAsync(
        DualDatabase database, Guid tenant)
    {
        var storageRoot = Path.Combine(
            Path.GetTempPath(), "fixedfy-attachments-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storageRoot);
        try
        {
            var storage = new LocalFileStorage(
                Options.Create(new LocalFileStorageOptions { RootPath = storageRoot }),
                NullLogger<LocalFileStorage>.Instance);

            return await UploadAttachmentAsync(database, storage, BuildDeterministicContent(), tenant);
        }
        finally
        {
            try
            {
                Directory.Delete(storageRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }

    /// <summary>Guarda el contenido en el storage REAL (clave opaca del proveedor) y persiste
    /// la hija vía raíz con <c>SaveChangesAsync</c> (estampado de sombras desde la raíz
    /// propietaria).</summary>
    private static async Task<string> UploadAttachmentAsync(
        DualDatabase database,
        LocalFileStorage storage,
        byte[] content,
        Guid tenant)
    {
        var storageKey = await storage.SaveAsync(
            new MemoryStream(content), StoredContentType.ApplicationPdf);

        await using var context = database.CreateContext(new TestTenantContext(tenant));
        var repository = new EfIncidentRepository(context);
        var incident = await repository.GetAsync(
            await LoadIncidentIdAsync(database, tenant),
            TicketingOrganizationId.From(tenant));
        Assert.NotNull(incident);

        Assert.True(incident!.AddAttachment(
            storageKey,
            "informe.pdf",
            StoredContentType.ApplicationPdf,
            content.Length,
            ActorId.From(Guid.NewGuid()),
            new TestClock(Base)).IsSuccess);

        await repository.SaveChangesAsync();
        return storageKey;
    }
    /// <summary>Siembra una organización con un reporter y UNA incidencia del tenant.</summary>
    private static async Task<Guid> SeedTenantWithIncidentAsync(
        DualDatabase database, string? slug = null)
    {
        await using var seedContext = database.CreateContext(NullTenantContext.Instance);
        var clock = new TestClock(Base);

        var organization = Organization.Provision(
            "Org Adjuntos", slug is null ? $"org-att-{Guid.NewGuid():N}" : $"org-att-{slug}-{Guid.NewGuid():N}",
            null, clock).Value;

        var reporter = User.Create(
            Email.Create($"reporter-{Guid.NewGuid():N}@fixedfy.test").Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;
        Assert.True(organization.AddMembership(
            reporter.Id, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);

        var category = Category.Create(
            TicketingOrganizationId.From(organization.Id.Value), "Redes", null, clock).Value;
        var priority = Priority.Create(
            TicketingOrganizationId.From(organization.Id.Value), "Crítica", 4, clock).Value;

        seedContext.Users.Add(reporter);
        seedContext.Organizations.Add(organization);
        seedContext.Categories.Add(category);
        seedContext.Priorities.Add(priority);
        await seedContext.SaveChangesAsync();

        var incident = Fixedfy.Domain.Ticketing.Incident.Create(
            TicketingOrganizationId.From(organization.Id.Value),
            "INC-000001",
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            category.Id,
            priority.Id,
            ActorId.From(reporter.Id.Value),
            clock).Value;

        var repository = new EfIncidentRepository(seedContext);
        await repository.AddAsync(incident);
        await repository.SaveChangesAsync();

        return organization.Id.Value;
    }

    private static async Task<Guid> LoadIncidentIdAsync(DualDatabase database, Guid tenant)
    {
        await using var context = database.CreateContext(NullTenantContext.Instance);
        var row = await context.Incidents
            .IgnoreQueryFilters()
            .Where(incident => incident.OrganizationId == TicketingOrganizationId.From(tenant))
            .Select(incident => (Guid?)incident.Id)
            .SingleAsync();
        Assert.True(row.HasValue);
        return row.Value;
    }

    // ---------- helpers: infraestructura de BD efímera (patrón 007) ----------

    /// <summary>
    /// BD efímera por ejecución sobre el motor real (mismo patrón de
    /// <c>IncidentLifecycleDualDatabaseTests</c>). Expone consultas RAW de estructura.
    /// </summary>
    private sealed class DualDatabase : IAsyncDisposable
    {
        private readonly DbContextOptions<FixedfyDbContext> _options;
        private readonly ServiceProvider _provider;
        private readonly bool _isPostgres;

        private DualDatabase(DbContextOptions<FixedfyDbContext> options, ServiceProvider provider, string connectionString, bool isPostgres)
        {
            _options = options;
            _provider = provider;
            ConnectionString = connectionString;
            _isPostgres = isPostgres;
        }

        public string ConnectionString { get; }

        public static async Task<DualDatabase> CreateAsync(string provider, string connectionVariable)
        {
            var configuredConnectionString = Environment.GetEnvironmentVariable(connectionVariable);
            if (string.IsNullOrWhiteSpace(configuredConnectionString))
            {
                throw new InvalidOperationException(
                    $"Prueba pendiente: requiere un {provider} alcanzable y {connectionVariable} definida " +
                    "(service containers de CI). Excluir con --filter \"Requires!=docker\".");
            }

            var databaseName = "fixedfy_attachments_" + Guid.NewGuid().ToString("N");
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

            var database = new DualDatabase(options, sp, connectionString, isPostgres: string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase));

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

        public FixedfyDbContext CreateContext(ITenantContext tenantContext)
            => new(_options, tenantContext);

        public IServiceScope CreateScope() => _provider.CreateScope();

        public async Task<T> ExecuteScalarAsync<T>(string sql)
        {
            await using var connection = CreateRawConnection();
            await connection.OpenAsync();

            var command = connection.CreateCommand();
            command.CommandText = sql;
            var result = await command.ExecuteScalarAsync();

            return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
        }

        public Task<int> CountIndexAsync(string provider, string tableName, string indexName)
        {
            var sql = string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase)
                ? $"SELECT COUNT(*) FROM pg_indexes WHERE tablename = '{tableName}' AND indexname = '{indexName}'"
                : $"SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('{tableName}') AND name = '{indexName}'";

            return ExecuteScalarAsync<int>(sql);
        }

        private System.Data.Common.DbConnection CreateRawConnection() =>
            _isPostgres
                ? new NpgsqlConnection(ConnectionString)
                : new SqlConnection(ConnectionString);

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
                // Best effort: el contenedor es efímero y el fallo original manda.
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

    private sealed class TestClock(DateTimeOffset now) : Fixedfy.Domain.Abstractions.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
