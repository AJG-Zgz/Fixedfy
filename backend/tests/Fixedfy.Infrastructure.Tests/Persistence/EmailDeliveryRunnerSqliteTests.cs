using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using Fixedfy.Domain.Ticketing.ValueObjects;
using Fixedfy.Infrastructure.Notifications;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TicketingOrganizationId = Fixedfy.Domain.Ticketing.ValueObjects.OrganizationId;
using NotificationStatus = Fixedfy.Domain.Notification.ValueObjects.NotificationStatus;

namespace Fixedfy.Infrastructure.Tests.Persistence;

/// <summary>
/// Tarea 009/T2 offline (SQLite con la MIGRACIÓN REAL): el runner del job de entrega de email
/// <see cref="EmailNotificationDeliveryRunner"/> con un <see cref="IEmailSender"/> FAKE (el
/// sender real jamás se instancia en tests). Cubre: Pending→Sent (+SentAt) con dirección y
/// plantilla resueltas; 3 fallos → Dead con Attempts=3 y código técnico sin PII; dirección no
/// resuelta → Failed (sin quemar Dead antes de tiempo); SMTP sin configurar → tick SKIPPED que
/// NO consume la cola; incidente purgado → IncidentMissing; escritura POR FILA con el tenant
/// de la fila VALIDADA por el <c>TenantWriteInterceptor</c> (D4/016, registrado en las opciones
/// de este fixture); idioma por DESTINATARIO (<c>User.PreferredLanguage</c> del join, integración
/// T3; fallback a la configuración ante dato vacío del perfil).
/// </summary>
public sealed class EmailDeliveryRunnerSqliteTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly string FromAddress = "noreply@fixedfy.test";

    [Fact]
    public async Task ExecuteOnce_PendingEmailWithResolvedRecipient_MarksSent()
    {
        await using var harness = await RunnerHarness.CreateAsync(smtpConfigured: true);
        var (tenant, user, email, incidentId) = await harness.SeedTenantWithIncidentAsync("org-a", "INC-000001");
        var notification = await harness.SeedPendingEmailAsync(tenant, user, incidentId);

        var outcome = await harness.Runner.ExecuteOnceAsync();

        Assert.False(outcome.Skipped);
        Assert.Equal(1, outcome.Examined);
        Assert.Equal(1, outcome.Sent);
        Assert.Equal(0, outcome.Failed);

        var message = Assert.Single(harness.Sender.SentMessages);
        Assert.Equal(email, message.To);
        Assert.Equal("Asignación de incidencia INC-000001", message.Subject);
        Assert.Contains("INC-000001", message.Body, StringComparison.Ordinal);

        await using var verifyContext = harness.CreateContext(new FixedTenantContext(tenant));
        var stored = await verifyContext.Notifications
            .SingleAsync(n => n.Id == Fixedfy.Domain.Notification.ValueObjects.NotificationId.From(notification.Id.Value));

        Assert.Equal(NotificationStatus.Sent, stored.Status);
        Assert.NotNull(stored.SentAt);
        Assert.Null(stored.LastErrorCode);
        Assert.Equal(0, stored.Attempts);
    }

    [Fact]
    public async Task ExecuteOnce_ThreeFailures_TransitionsPendingToDead()
    {
        await using var harness = await RunnerHarness.CreateAsync(smtpConfigured: true);
        var (tenant, user, _, incidentId) = await harness.SeedTenantWithIncidentAsync("org-a", "INC-000001");
        var notification = await harness.SeedPendingEmailAsync(tenant, user, incidentId);
        harness.Sender.FailuresRemaining = 3;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var outcome = await harness.Runner.ExecuteOnceAsync();

            Assert.False(outcome.Skipped);
            if (attempt < 3)
            {
                Assert.Equal(NotificationStatus.Failed, await harness.LoadStatusAsync(tenant, notification.Id.Value));
                Assert.Equal(1, outcome.Failed);
            }
            else
            {
                // US-3: con 3 fallos → Dead (DLQ), la respuesta HTTP original intacta.
                Assert.Equal(NotificationStatus.Dead, await harness.LoadStatusAsync(tenant, notification.Id.Value));
            }
        }

        await using var verifyContext = harness.CreateContext(new FixedTenantContext(tenant));
        var stored = await verifyContext.Notifications
            .SingleAsync(n => n.Id == Fixedfy.Domain.Notification.ValueObjects.NotificationId.From(notification.Id.Value));

        Assert.Equal(NotificationStatus.Dead, stored.Status);
        Assert.Equal(3, stored.Attempts);
        Assert.Equal(EmailNotificationDeliveryRunner.SmtpFailureCode, stored.LastErrorCode);
        Assert.Null(stored.SentAt);

        // DLQ: el cuarto tick ya no la ve (terminal).
        harness.Sender.FailuresRemaining = 0;
        var drain = await harness.Runner.ExecuteOnceAsync();
        Assert.Equal(0, drain.Examined);
    }

    [Fact]
    public async Task ExecuteOnce_UnresolvedRecipient_RecordsTechnicalFailureWithoutBurningDead()
    {
        await using var harness = await RunnerHarness.CreateAsync(smtpConfigured: true);
        var (tenant, _, _, _) = await harness.SeedTenantWithIncidentAsync("org-a", "INC-000001");
        var ghostUserId = Guid.Parse("99999999-9999-9999-9999-999999999999");
        var notification = await harness.SeedPendingEmailAsync(tenant, ghostUserId);

        var outcome = await harness.Runner.ExecuteOnceAsync();

        Assert.False(outcome.Skipped);
        Assert.Equal(0, outcome.Sent);
        Assert.Empty(harness.Sender.SentMessages); // jamás se intenta enviar sin dirección

        await using var verifyContext = harness.CreateContext(new FixedTenantContext(tenant));
        var stored = await verifyContext.Notifications
            .SingleAsync(n => n.Id == Fixedfy.Domain.Notification.ValueObjects.NotificationId.From(notification.Id.Value));

        Assert.Equal(NotificationStatus.Failed, stored.Status); // NO Dead al primer fallo
        Assert.Equal(1, stored.Attempts);
        Assert.Equal(EmailNotificationDeliveryRunner.UnresolvedRecipientCode, stored.LastErrorCode);
    }

    [Fact]
    public async Task ExecuteOnce_SmtpNotConfigured_SkipsTick_QueueNotConsumed()
    {
        await using var harness = await RunnerHarness.CreateAsync(smtpConfigured: false);
        var (tenant, user, _) = await harness.SeedTenantAsync("org-a");
        var notification = await harness.SeedPendingEmailAsync(tenant, user);

        var outcome = await harness.Runner.ExecuteOnceAsync();

        // Fail-closed: una configuración incompleta NO es un fallo de entrega (no quema reintentos).
        Assert.True(outcome.Skipped);
        Assert.Equal(0, outcome.Examined);
        Assert.Empty(harness.Sender.SentMessages);
        Assert.Equal(NotificationStatus.Pending, await harness.LoadStatusAsync(tenant, notification.Id.Value));
    }

    [Fact]
    public async Task ExecuteOnce_IncidentPurged_RecordsIncidentMissing()
    {
        await using var harness = await RunnerHarness.CreateAsync(smtpConfigured: true);

        // Incidencia con id inexistente (purgada por retención): sin reference no hay plantilla.
        var (tenant, user, _) = await harness.SeedTenantAsync("org-a");
        var notification = await harness.SeedPendingEmailAsync(tenant, user, incidentId: Guid.NewGuid());

        await harness.Runner.ExecuteOnceAsync();

        await using var verifyContext = harness.CreateContext(new FixedTenantContext(tenant));
        var stored = await verifyContext.Notifications
            .SingleAsync(n => n.Id == Fixedfy.Domain.Notification.ValueObjects.NotificationId.From(notification.Id.Value));

        Assert.Equal(NotificationStatus.Failed, stored.Status);
        Assert.Equal(EmailNotificationDeliveryRunner.IncidentMissingCode, stored.LastErrorCode);
    }

    /// <summary>T3 (spec 009, D5/US-3): el idioma de la plantilla es el PreferredLanguage del
    /// DESTINATARIO (resuelto en el join Membership×Users), ya no la configuración.</summary>
    [Fact]
    public async Task ExecuteOnce_UserPreferredLanguage_DrivesTemplateLanguage()
    {
        await using var harness = await RunnerHarness.CreateAsync(smtpConfigured: true);
        var (tenant, user, _, incidentId) = await harness.SeedTenantWithIncidentAsync("org-a", "INC-000007");
        await harness.SetUserPreferredLanguageAsync(tenant, user, "en");
        await harness.SeedPendingEmailAsync(tenant, user, incidentId);

        await harness.Runner.ExecuteOnceAsync();

        var message = Assert.Single(harness.Sender.SentMessages);
        Assert.Equal("Incident INC-000007 assigned to you", message.Subject);
    }

    /// <summary>T3: un usuario SIN PreferredLanguage (dato legacy/vacío — el Domain no lo permite,
    /// simulado por siembra directa) pliega al default configurado
    /// (Notification:EmailDelivery:DefaultLanguage). El renderer además pliega valores
    /// desconocidos al default — un dato corrupto jamás rompe la entrega.</summary>
    [Fact]
    public async Task ExecuteOnce_EmptyUserLanguage_FallsBackToConfiguredDefault()
    {
        await using var harness = await RunnerHarness.CreateAsync(
            smtpConfigured: true, defaultLanguage: "en");
        var (tenant, user, _, incidentId) = await harness.SeedTenantWithIncidentAsync("org-a", "INC-000008");
        await harness.SetUserPreferredLanguageAsync(tenant, user, "");
        await harness.SeedPendingEmailAsync(tenant, user, incidentId);

        await harness.Runner.ExecuteOnceAsync();

        var message = Assert.Single(harness.Sender.SentMessages);
        Assert.Equal("Incident INC-000008 assigned to you", message.Subject);
    }

    [Fact]
    public async Task ExecuteOnce_MultiTenantBatch_EachRowWrittenUnderItsOwnTenant()
    {
        await using var harness = await RunnerHarness.CreateAsync(smtpConfigured: true);
        var (tenantA, userA, _, incidentIdA) = await harness.SeedTenantWithIncidentAsync("org-a", "INC-000001");
        var (tenantB, userB, _, incidentIdB) = await harness.SeedTenantWithIncidentAsync("org-b", "INC-000002");

        await harness.SeedPendingEmailAsync(tenantA, userA, incidentIdA);
        await harness.SeedPendingEmailAsync(tenantB, userB, incidentIdB);

        var outcome = await harness.Runner.ExecuteOnceAsync();

        Assert.Equal(2, outcome.Examined);
        Assert.Equal(2, outcome.Sent);

        // Cada fila persistió bajo SU tenant con el interceptor fail-closed en el camino: si el
        // contexto por-fila no coincidiera con la fila, el save habría lanzado
        // TenantWriteViolationException y el tick no habría entregado.
        await using var contextA = harness.CreateContext(new FixedTenantContext(tenantA));
        Assert.Equal(1, await contextA.Notifications
            .CountAsync(n => n.Channel == Fixedfy.Domain.Notification.ValueObjects.NotificationChannel.Email
                && n.Status == NotificationStatus.Sent));
        await using var contextB = harness.CreateContext(new FixedTenantContext(tenantB));
        Assert.Equal(1, await contextB.Notifications
            .CountAsync(n => n.Channel == Fixedfy.Domain.Notification.ValueObjects.NotificationChannel.Email
                && n.Status == NotificationStatus.Sent));
    }

    // ---------- harness ----------

    /// <summary>BD SQLite en memoria + DI mínima del runner, con el
    /// <c>TenantWriteInterceptor</c> REGISTRADO en las opciones (validación fail-closed real).</summary>
    private sealed class RunnerHarness : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<FixedfyDbContext> _options;
        private readonly ServiceProvider _provider;
        private bool _migrated;

        private RunnerHarness(
            SqliteConnection connection,
            DbContextOptions<FixedfyDbContext> options,
            ServiceProvider provider,
            RecordingEmailSender sender,
            EmailNotificationDeliveryRunner runner)
        {
            _connection = connection;
            _options = options;
            _provider = provider;
            Sender = sender;
            Runner = runner;
        }

        public RecordingEmailSender Sender { get; }

        public EmailNotificationDeliveryRunner Runner { get; }

        public static async Task<RunnerHarness> CreateAsync(bool smtpConfigured, string defaultLanguage = "es")
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();

            var options = new DbContextOptionsBuilder<FixedfyDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(new TenantWriteInterceptor(Fixedfy.Infrastructure.Persistence.NullTenantContext.Instance))
                .Options;

            var sender = new RecordingEmailSender();
            var smtp = smtpConfigured
                ? new SmtpOptions { Host = "smtp.test", Port = 25, FromAddress = FromAddress }
                : new SmtpOptions(); // sin Host: canal deshabilitado (fail-closed)

            var services = new ServiceCollection();
            // El repo scoped construye un FixedfyDbContext vía DI: registra el CONTEXTO (no solo
            // sus opciones) sobre la MISMA conexión compartida; el queue reader ignora filtros,
            // así que el tenant del contexto es irrelevante (NullTenant).
            services.AddDbContext<FixedfyDbContext>(db =>
            {
                db.UseSqlite(connection)
                    .AddInterceptors(new TenantWriteInterceptor(
                        Fixedfy.Infrastructure.Persistence.NullTenantContext.Instance));
            });
            services.AddSingleton<Fixedfy.Application.Ports.ITenantContext>(
                Fixedfy.Infrastructure.Persistence.NullTenantContext.Instance);
            services.AddSingleton<Fixedfy.Application.Ports.IEmailSender>(sender);
            services.AddSingleton<EmailNotificationTemplateRenderer>();
            services.AddSingleton<IOptions<SmtpOptions>>(Options.Create(smtp));
            services.AddSingleton<IOptions<EmailDeliveryOptions>>(Options.Create(new EmailDeliveryOptions
            {
                DefaultLanguage = defaultLanguage,
                BatchSize = 20,
            }));
            services.AddSingleton<IDateTimeProvider>(new FixedTestClock(Base));
            services.AddScoped<INotificationRepository, EfNotificationRepository>();
            var provider = services.BuildServiceProvider();

            var runner = new EmailNotificationDeliveryRunner(
                provider.GetRequiredService<IServiceScopeFactory>(),
                sender,
                provider.GetRequiredService<EmailNotificationTemplateRenderer>(),
                provider.GetRequiredService<IOptions<SmtpOptions>>(),
                provider.GetRequiredService<IOptions<EmailDeliveryOptions>>(),
                provider.GetRequiredService<IDateTimeProvider>(),
                NullLogger<EmailNotificationDeliveryRunner>.Instance);

            var harness = new RunnerHarness(connection, options, provider, sender, runner);

            // La MIGRACIÓN REAL debe aplicar antes de sembrar (patrón de los fixtures SQLite).
            harness.CreateContext(Fixedfy.Infrastructure.Persistence.NullTenantContext.Instance);
            await Task.CompletedTask;

            return harness;
        }

        public FixedfyDbContext CreateContext(Fixedfy.Application.Ports.ITenantContext tenantContext)
        {
            var context = new FixedfyDbContext(_options, tenantContext);
            if (!_migrated)
            {
                context.Database.Migrate();
                _migrated = true;
            }

            return context;
        }

        public async Task<(Guid Tenant, Guid User, string Email)> SeedTenantAsync(string slug)
        {
            await using var seedContext = CreateContext(Fixedfy.Infrastructure.Persistence.NullTenantContext.Instance);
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

        /// <summary>Organización + membership + incidencia con la reference pedida (el id de la
        /// incidencia viaja para que las filas email pending la referencien de verdad).</summary>
        public async Task<(Guid Tenant, Guid User, string Email, Guid IncidentId)> SeedTenantWithIncidentAsync(
            string slug, string reference)
        {
            var (tenant, user, email) = await SeedTenantAsync(slug);

            await using var seedContext = CreateContext(new FixedTenantContext(tenant));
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

        /// <summary>Fila email Pending del destinatario pedida (factory de Domain, sin PII).</summary>
        public async Task<Fixedfy.Domain.Notification.Notification> SeedPendingEmailAsync(
            Guid tenant, Guid recipientUserId, Guid? incidentId = null)
        {
            var notification = Fixedfy.Domain.Notification.Notification.ForIncidentAssignedEmail(
                Fixedfy.Domain.Notification.ValueObjects.NotificationId.Create(),
                Fixedfy.Domain.Notification.ValueObjects.OrganizationId.From(tenant),
                Fixedfy.Domain.Notification.ValueObjects.UserId.From(recipientUserId),
                incidentId ?? Guid.NewGuid(),
                Base,
                new FixedTestClock(Base));

            await using var writeContext = CreateContext(new FixedTenantContext(tenant));
            await writeContext.Notifications.AddAsync(notification);
            await writeContext.SaveChangesAsync();

            return notification;
        }

        public async Task<NotificationStatus> LoadStatusAsync(Guid tenant, Guid notificationId)
        {
            await using var context = CreateContext(new FixedTenantContext(tenant));
            var stored = await context.Notifications
                .SingleAsync(n => n.Id == Fixedfy.Domain.Notification.ValueObjects.NotificationId.From(notificationId));
            return stored.Status;
        }

        /// <summary>Sobrescribe el idioma del usuario POR SIEMBRA directa (sin pasar por el
        /// agregado — los tests del runner necesitan el camino T3 del join: idioma por
        /// destinatario, incluso datos legacy que el Domain no permitiría, para el fallback).</summary>
        public async Task SetUserPreferredLanguageAsync(Guid tenant, Guid userId, string? language)
        {
            await using var context = CreateContext(new FixedTenantContext(tenant));
            var user = await context.Users
                .SingleAsync(candidate => candidate.Id == UserId.From(userId));
            context.Entry(user).Property("PreferredLanguage").CurrentValue = language;
            await context.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _provider.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class FixedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }
}
