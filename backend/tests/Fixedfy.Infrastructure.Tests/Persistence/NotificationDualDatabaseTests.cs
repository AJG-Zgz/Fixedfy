using System.Globalization;
using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Notifications;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;
using NotificationChannel = Fixedfy.Domain.Notification.ValueObjects.NotificationChannel;
using NotificationId = Fixedfy.Domain.Notification.ValueObjects.NotificationId;
using NotificationStatus = Fixedfy.Domain.Notification.ValueObjects.NotificationStatus;
using NotificationAggregate = Fixedfy.Domain.Notification.Notification;
using NotificationOrganizationId = Fixedfy.Domain.Notification.ValueObjects.OrganizationId;
using NotificationUserId = Fixedfy.Domain.Notification.ValueObjects.UserId;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 009/T2 dual-BD (AGENTS §4: Postgres + SQL Server): la migración <c>AddNotifications</c>
/// (estructura REAL: tabla/columnas/índices/SIN FK, aplicada por <c>MigrateAsync</c> en el motor
/// real — la lección de 007), el filtro global de tenant con datos reales (cross-tenant
/// invisible), el feed SOLO InApp y el ciclo completo del job de entrega con
/// <c>IEmailSender</c> fake: Pending → <c>Sent</c> (+SentAt) y 3 fallos → <c>Dead</c>
/// persistidos en BD real, con cada escritura POR FILA validada por el
/// <c>TenantWriteInterceptor</c> (D4/016) registrado en las opciones. Mismo patrón de
/// <c>AttachmentDualDatabaseTests</c> (spec 008): cadena del entorno
/// (<c>FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING</c> / <c>FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING</c>)
/// con SOLO el nombre de BD sustituido por una BD efímera <c>fixedfy_notifications_&lt;guid&gt;</c>;
/// <c>MigrateAsync()</c> al crear y <c>EnsureDeletedAsync()</c> al liberar. Sin las variables el
/// test falla con mensaje claro: excluir en local con <c>--filter "Requires!=docker"</c>.
/// </summary>
public sealed class NotificationDualDatabaseTests
{
    private const string PostgresConnectionVariable = "FIXEDFY_TEST_POSTGRES_CONNECTIONSTRING";
    private const string SqlServerConnectionVariable = "FIXEDFY_TEST_SQLSERVER_CONNECTIONSTRING";

    private static readonly DateTimeOffset Base = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly string FromAddress = "noreply@fixedfy.test";

    // ---------- 1. Migración aditiva en el motor real (estructura) ----------

    /// <summary>
    /// La migración se aplica en el motor real y deja la estructura EXACTA: tabla
    /// <c>Notifications</c> con las OCHO columnas no nullable; los tres índices (aislamiento de
    /// la convención, feed del destinatario US-4 y cola del job US-3); y NINGUNA FK (integridad
    /// lógica, patrón 006/008). Consultas agnósticas sobre <c>information_schema</c> (y catálogo
    /// del motor SOLO para la existencia de índices).
    /// </summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Migration_AppliesOnRealEngine_WithNotificationsStructure(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        // Tabla nueva de las notificaciones.
        Assert.Equal(1, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'Notifications'"));

        // Las OCHO columnas no nullable (sin backfill: tabla nueva sin datos previos).
        Assert.Equal(8, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.columns " +
            "WHERE table_name = 'Notifications' AND is_nullable = 'NO' " +
            "AND column_name IN ('Id', 'OrganizationId', 'RecipientUserId', 'Type', " +
            "'Channel', 'Status', 'Attempts', 'OccurredAt')"));

        // Nullable (máquina de estados + overlays): LastErrorCode, IncidentId, PayloadRef, SentAt, ReadAt.
        Assert.Equal(5, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.columns " +
            "WHERE table_name = 'Notifications' AND is_nullable = 'YES' " +
            "AND column_name IN ('LastErrorCode', 'IncidentId', 'PayloadRef', 'SentAt', 'ReadAt')"));

        // Índices: aislamiento (convención), feed del destinatario (US-4) y cola del job (US-3).
        Assert.Equal(1, await database.CountIndexAsync(provider, "Notifications", "IX_Notifications_OrganizationId"));
        Assert.Equal(1, await database.CountIndexAsync(provider, "Notifications", "IX_Notifications_OrganizationId_RecipientUserId_ReadAt"));
        Assert.Equal(1, await database.CountIndexAsync(provider, "Notifications", "IX_Notifications_Status"));

        // SIN FK: integridad lógica (jamás cascadas entre contextos), patrón 006/008.
        Assert.Equal(0, await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM information_schema.table_constraints " +
            "WHERE constraint_type = 'FOREIGN KEY' AND table_name = 'Notifications'"));
    }

    // ---------- 2. Filtro global de tenant con datos reales (US-5) ----------

    /// <summary>Dos organizaciones con notificaciones: el feed del contexto A es invisible para
    /// B y viceversa; elownership del destinatario también aplica en el motor real.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task Notification_GlobalTenantFilter_HidesCrossTenantRows(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        var tenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var tenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var userA = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var userB = Guid.Parse("44444444-4444-4444-4444-444444444444");

        await database.AddNotificationAsync(InApp(tenantA, userA));
        await database.AddNotificationAsync(InApp(tenantB, userB));

        // Contexto A: ve SU notificación; la de B es indistinguible de una inexistente (sin oráculo).
        await using var contextA = database.CreateContext(new TestTenantContext(tenantA));
        var repositoryA = new EfNotificationRepository(contextA);

        Assert.Equal(1, await repositoryA.CountAsync(
            NotificationOrganizationId.From(tenantA), userA, unreadOnly: false));
        Assert.Equal(0, await repositoryA.CountAsync(
            NotificationOrganizationId.From(tenantA), userB, unreadOnly: false));
        Assert.Equal(0, await repositoryA.CountAsync(
            NotificationOrganizationId.From(tenantB), userB, unreadOnly: false));

        // Feed solo InApp: una fila EMAIL del tenant jamás entra al feed (contrato del puerto).
        await database.AddNotificationAsync(EmailPending(tenantA, userA, Guid.NewGuid()));
        Assert.Equal(1, await repositoryA.CountAsync(
            NotificationOrganizationId.From(tenantA), userA, unreadOnly: false));
        var feed = await repositoryA.ListPagedAsync(
            NotificationOrganizationId.From(tenantA), userA, unreadOnly: false, page: 1, pageSize: 100);
        Assert.All(feed, notification => Assert.Equal(NotificationChannel.InApp, notification.Channel));
    }

    // ---------- 3. Job de entrega end-to-end en BD real (US-3) ----------

    /// <summary>Pending → Sent con dirección/plantilla resueltas, persistido en el MOTOR real;
    /// y 3 fallos SMTP → Dead con Attempts=3 y código técnico, también en el MOTOR real. Cada
    /// escritura del runner pasa por contexto POR FILA + <c>TenantWriteInterceptor</c> real.</summary>
    [Theory]
    [InlineData("Postgres", PostgresConnectionVariable)]
    [InlineData("SqlServer", SqlServerConnectionVariable)]
    [Trait("Requires", "docker")]
    public async Task DeliveryJob_PersistsMachineTransitions_OnRealEngine(
        string provider,
        string connectionVariable)
    {
        await using var database = await DualDatabase.CreateAsync(provider, connectionVariable);

        var (tenant, user, email, incidentId) = await SeedTenantWithIncidentAsync(database, "org-dual", "INC-000001");
        var notification = await database.AddNotificationAsync(EmailPending(tenant, user, incidentId));

        // Éxito: el mensaje sale por el fake con la dirección resuelta por JOIN y la plantilla ES.
        var (outcome, sender) = await database.RunDeliveryOnceAsync(
            smtpConfigured: true,
            defaultLanguage: "es");
        Assert.Equal(1, outcome.Sent);
        Assert.Equal(0, outcome.Failed);

        var message = Assert.Single(sender.SentMessages);
        Assert.Equal(email, message.To);
        Assert.Equal("Asignación de incidencia INC-000001", message.Subject);

        var stored = await database.LoadNotificationAsync(tenant, notification.Id.Value);
        Assert.Equal(NotificationStatus.Sent, stored.Status);
        Assert.NotNull(stored.SentAt);
        Assert.Equal(0, stored.Attempts);

        // 3 fallos → Dead (DLQ), con la fila persistida en el motor real bajo SU tenant.
        var (tenant2, _, _, incidentId2) = await SeedTenantWithIncidentAsync(database, "org-dual-b", "INC-000002");
        var doomed = await database.AddNotificationAsync(EmailPending(tenant2, tenant2 /* ghost */, incidentId2));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await database.RunDeliveryOnceAsync(smtpConfigured: true, defaultLanguage: "es");
        }

        var dead = await database.LoadNotificationAsync(tenant2, doomed.Id.Value);
        Assert.Equal(NotificationStatus.Dead, dead.Status);
        Assert.Equal(3, dead.Attempts);
        Assert.Equal(EmailNotificationDeliveryRunner.UnresolvedRecipientCode, dead.LastErrorCode);
        Assert.Null(dead.SentAt);
    }

    // ---------- helpers: seed y ciclo de notificación ----------

    private static NotificationAggregate InApp(Guid tenant, Guid user) =>
        NotificationAggregate.ForIncidentAssignedInApp(
            NotificationId.Create(), NotificationOrganizationId.From(tenant),
            NotificationUserId.From(user), Guid.NewGuid(), Base, new FixedTestClock(Base));

    private static NotificationAggregate EmailPending(Guid tenant, Guid user, Guid incidentId) =>
        NotificationAggregate.ForIncidentAssignedEmail(
            NotificationId.Create(), NotificationOrganizationId.From(tenant),
            NotificationUserId.From(user), incidentId, Base, new FixedTestClock(Base));

    /// <summary>Organización + reporter con membership + incidencia con la reference pedida
    /// (el id de la incidencia viaja para que las filas email pending la referencien).</summary>
    private static async Task<(Guid Tenant, Guid User, string Email, Guid IncidentId)> SeedTenantWithIncidentAsync(
        DualDatabase database, string slug, string reference)
    {
        var (tenant, user, email) = await SeedTenantAsync(database, slug);
        await using var seedContext = database.CreateContext(new TestTenantContext(tenant));
        var incident = Fixedfy.Domain.Ticketing.Incident.Create(
            TicketingOrganizationId.From(tenant),
            reference,
            "Impresora atascada",
            "La impresora de recepción se atasca con cada trabajo.",
            CategoryId.From(Guid.NewGuid()),
            PriorityId.From(Guid.NewGuid()),
            ActorId.From(user),
            new FixedTestClock(Base)).Value;

        await seedContext.Incidents.AddAsync(incident);
        await seedContext.SaveChangesAsync();

        return (tenant, user, email, incident.Id.Value);
    }

    private static async Task<(Guid Tenant, Guid User, string Email)> SeedTenantAsync(DualDatabase database, string slug)
    {
        await using var seedContext = database.CreateContext(NullTenantContext.Instance);
        var clock = new FixedTestClock(Base);

        var organization = Organization.Provision(
            $"Org {slug}", $"{slug}-{Guid.NewGuid():N}", null, clock).Value;
        var user = User.Create(
            Email.Create($"{slug}-{Guid.NewGuid():N}@fixedfy.test").Value,
            PasswordHash.CreateFromHash("hash"),
            clock).Value;
        Assert.True(organization.AddMembership(
            user.Id, Role.Reporter, MembershipStatus.Active, passwordChangeRequired: false, clock).IsSuccess);

        seedContext.Users.Add(user);
        seedContext.Organizations.Add(organization);
        await seedContext.SaveChangesAsync();

        return (organization.Id.Value, user.Id.Value, user.Email.Value);
    }

    // ---------- helpers: infraestructura de BD efímera (patrón 007/008) ----------

    /// <summary>BD efímera por ejecución sobre el motor real + runner de entrega con DI mínima.</summary>
    private sealed class DualDatabase : IAsyncDisposable
    {
        private readonly DbContextOptions<FixedfyDbContext> _options;
        private readonly DbContextOptions<FixedfyDbContext> _runnerOptions;
        private readonly ServiceProvider _provider;
        private readonly bool _isPostgres;

        private DualDatabase(
            DbContextOptions<FixedfyDbContext> options,
            DbContextOptions<FixedfyDbContext> runnerOptions,
            ServiceProvider provider,
            string connectionString,
            bool isPostgres)
        {
            _options = options;
            _runnerOptions = runnerOptions;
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

            var databaseName = "fixedfy_notifications_" + Guid.NewGuid().ToString("N");
            var connectionString = WithDatabaseName(provider, configuredConnectionString, databaseName);

            var options = new DbContextOptionsBuilder<FixedfyDbContext>();
            ConfigureProvider(options, provider, connectionString);

            // Opciones DEL RUNNER: las escrituras por fila llevan el TenantWriteInterceptor real
            // (D4/016) — la validación fail-closed corre en el motor real (el contexto por fila
            // resuelve el tenant DESDE la fila, así que el interceptor lo admite).
            var runnerOptions = new DbContextOptionsBuilder<FixedfyDbContext>();
            ConfigureProvider(runnerOptions, provider, connectionString);
            runnerOptions.AddInterceptors(new TenantWriteInterceptor(NullTenantContext.Instance));

            var services = new ServiceCollection();
            services.AddSingleton<ITenantContext>(NullTenantContext.Instance);
            services.AddDbContext<FixedfyDbContext>((_, dbOptions) =>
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

            var database = new DualDatabase(options.Options, runnerOptions.Options, sp, connectionString,
                isPostgres: string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase));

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

        private static void ConfigureProvider(
            DbContextOptionsBuilder<FixedfyDbContext> builder,
            string provider,
            string connectionString)
        {
            if (string.Equals(provider, "Postgres", StringComparison.OrdinalIgnoreCase))
            {
                builder.UseNpgsql(connectionString);
            }
            else if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                builder.UseSqlServer(connectionString);
            }
            else
            {
                throw new InvalidOperationException($"Proveedor de pruebas no soportado: '{provider}'.");
            }
        }

        public IServiceScope CreateScope() => _provider.CreateScope();

        public async Task<NotificationAggregate> AddNotificationAsync(NotificationAggregate notification)
        {
            await using var context = CreateContext(new TestTenantContext(notification.OrganizationId.Value));
            await context.Notifications.AddAsync(notification);
            await context.SaveChangesAsync();
            return notification;
        }

        public async Task<NotificationAggregate> LoadNotificationAsync(Guid tenant, Guid notificationId)
        {
            await using var context = CreateContext(new TestTenantContext(tenant));
            var stored = await context.Notifications
                .SingleAsync(n => n.Id == NotificationId.From(notificationId));
            return stored;
        }

        public async Task<(EmailDeliveryTickOutcome Outcome, RecordingEmailSender Sender)> RunDeliveryOnceAsync(
            bool smtpConfigured,
            string defaultLanguage)
        {
            var senderFake = new RecordingEmailSender();

            var services = new ServiceCollection();
            // El repo scoped activa el FixedfyDbContext vía DI: registra el CONTEXTO con el
            // MISMO proveedor/cadena (patrón del harness SQLite; sin esto el tick devuelve 0).
            services.AddDbContext<FixedfyDbContext>((_, dbOptions) =>
            {
                if (_isPostgres)
                {
                    dbOptions.UseNpgsql(ConnectionString);
                }
                else
                {
                    dbOptions.UseSqlServer(ConnectionString);
                }
            });
            services.AddSingleton(_runnerOptions);
            services.AddSingleton<ITenantContext>(NullTenantContext.Instance);
            services.AddSingleton<IEmailSender>(senderFake);
            services.AddSingleton<EmailNotificationTemplateRenderer>();
            services.AddSingleton<IOptions<SmtpOptions>>(Options.Create(smtpConfigured
                ? new SmtpOptions { Host = "smtp.test", Port = 25, FromAddress = FromAddress }
                : new SmtpOptions()));
            services.AddSingleton<IOptions<EmailDeliveryOptions>>(Options.Create(new EmailDeliveryOptions
            {
                DefaultLanguage = defaultLanguage,
                BatchSize = 20,
            }));
            services.AddSingleton<Fixedfy.Application.Ports.IDateTimeProvider>(new FixedTestClock(Base));
            services.AddScoped<INotificationRepository, EfNotificationRepository>();

            using var provider = services.BuildServiceProvider();
            var runner = new EmailNotificationDeliveryRunner(
                provider.GetRequiredService<IServiceScopeFactory>(),
                senderFake,
                provider.GetRequiredService<EmailNotificationTemplateRenderer>(),
                provider.GetRequiredService<IOptions<SmtpOptions>>(),
                provider.GetRequiredService<IOptions<EmailDeliveryOptions>>(),
                provider.GetRequiredService<IDateTimeProvider>(),
                NullLogger<EmailNotificationDeliveryRunner>.Instance);

            var outcome = await runner.ExecuteOnceAsync();
            return (outcome, senderFake);
        }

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
}
