using System.Globalization;
using Fixedfy.Application.Identity.Options;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Notification.Ports;
using Fixedfy.Application.Persistence;
using Fixedfy.Application.Ports;
using Fixedfy.Application.Storage;
using Fixedfy.Application.Ticketing.Files;
using Fixedfy.Application.Ticketing.Ports;
using Fixedfy.Domain.Identity;
using Fixedfy.Infrastructure.Billing;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Environments;
using Fixedfy.Infrastructure.Identity;
using Fixedfy.Infrastructure.Identity.Cryptography;
using Fixedfy.Infrastructure.Notifications;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Persistence.Repositories;
using Fixedfy.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fixedfy.Infrastructure;

/// <summary>
/// Composición de Infrastructure. La capa Api consume puertos (<see cref="IFileStorage"/>,
/// <see cref="IDatabaseReadinessProbe"/>) y nunca el <c>DbContext</c> (AGENTS.md §2).
/// </summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>Clave de cadena de conexión esperada: <c>ConnectionStrings:Database</c>.</summary>
    public const string DatabaseConnectionStringName = "Database";

    private const string ProviderKey = "Provider";

    /// <summary>
    /// Registra persistencia y almacenamiento según configuración (<c>Database:Provider</c>,
    /// <c>Storage:Provider</c>).
    /// </summary>
    /// <remarks>
    /// Tarea 3.4 completada: convención de filtro/índice por <c>OrganizationId</c> en
    /// <see cref="FixedfyDbContext"/>, factoría design-time (<see cref="FixedfyDbContextDesignTimeFactory"/>)
    /// y selector con <c>Sqlite</c> admitido solo en Development/Test (delta data-platform).
    /// Sigue sin haber modelo de negocio ni migraciones (spec 001, decisión P1): las entidades y
    /// sus <c>IEntityTypeConfiguration</c> legítimas llegan con la spec que defina tablas (003+).
    /// </remarks>
    /// <param name="environmentName">
    /// Nombre de entorno autoritativo (en Api: <c>builder.Environment.EnvironmentName</c>, tarea
    /// 3.5). Es la fuente que decide los gates por entorno (Sqlite, billing Mock); si no se pasa,
    /// la composición hace fallback a <c>configuration["environment"]</c> y luego a las variables
    /// <c>ASPNETCORE_ENVIRONMENT</c>/<c>DOTNET_ENVIRONMENT</c>. BE-03 (auditoría 10.2): los gates
    /// usan la allowlist única <see cref="Environments.SandboxEnvironments"/> — un entorno
    /// desconocido o nulo NO es sandbox (fail-closed; antes "desconocido == no-Production" y
    /// admitía Sqlite/Mock en Staging).
    /// </param>
    public static IServiceCollection AddFixedfyInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string? environmentName = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddFixedfyClock();
        services.AddFixedfyDatabase(configuration, environmentName);
        services.AddFixedfyFileStorage(configuration);
        services.AddFixedfyBilling(configuration, environmentName);
        services.AddFixedfyIdentity(configuration, environmentName);
        services.AddFixedfyTaxonomy();
        services.AddFixedfyTicketingIncidents();
        services.AddFixedfyNotification(configuration);
        return services;
    }

    /// <summary>
    /// Reloj único de la aplicación (tarea 3.2): singleton sin estado sobre el UTC del sistema.
    /// Application define el contrato (<c>IDateTimeProvider</c>) y aquí solo se cablea la
    /// implementación; los tests inyectan su propio reloj congelado (spec delta data-platform).
    /// </summary>
    private static IServiceCollection AddFixedfyClock(this IServiceCollection services)
    {
        var clock = new SystemDateTimeProvider();
        services.AddSingleton<Fixedfy.Application.Ports.IDateTimeProvider>(clock);
        services.AddSingleton<Fixedfy.Domain.Abstractions.IDateTimeProvider>(clock);
        return services;
    }

    private static IServiceCollection AddFixedfyDatabase(
        this IServiceCollection services,
        IConfiguration configuration,
        string? environmentName)
    {
        // Contexto de tenant con defecto nulo y seguro: mientras la tarea 3.5 (backend-implementer)
        // no registre en Api la implementación derivada del claim tenant_id del JWT, la convención
        // de FixedfyDbContext produce un filtro que no coincide con ninguna fila (nunca "todas").
        // TryAdd: si un host registra su ITenantContext antes, esa implementación gana sin duplicar.
        services.TryAddScoped<ITenantContext, NullTenantContext>();

        // Lectura DIFERIDA dentro de la acción de opciones: así ven tanto appsettings como las
        // fuentes inyectadas por WebApplicationFactory (que se aplican al Build, no antes —
        // causa raíz del fallo en hosts de prueba). La configuración inválida se reporta en el
        // primer uso (DbContext/health check degradado), no en el arranque.
        //
        // Spec 016/D4 (hallazgo DB-002/BE-201): el TenantWriteInterceptor (criterio estrella de
        // escritura fail-closed) viaja en las OPCIONES del contexto resuelto por DI — la vía
        // real de producción (Api y jobs) — con el ITenantContext SCOPED de la petición. La
        // resolución del tenant del interceptor es la MISMA de los filtros globales de lectura
        // (FixedfyDbContext.CurrentTenantId, enraizada en el ITenantContext): ambos canales
        // (lectura WHERE FALSE / escritura rechazada) comparten fuente y contrato. El
        // ITenantContext se registra JUSTO ARRIBA (TryAdd NullTenantContext por defecto), así
        // que la resolución del interceptor nunca falla. Contextos construidos a mano (seed de
        // desarrollo y contextos de prueba) montan sus propias opciones: ver el doc del
        // interceptor para su alcance honesto.
        services.AddDbContext<FixedfyDbContext>((serviceProvider, options) =>
        {
            var connectionString = RequireConnectionString(configuration);
            var provider = RequireConfiguration(configuration, $"Database:{ProviderKey}", "Database__Provider");

            switch (Normalize(provider))
            {
                case DatabaseProviders.PostgresKey:
                    options.UseNpgsql(connectionString);
                    break;
                case DatabaseProviders.SqlServerKey:
                    options.UseSqlServer(connectionString);
                    break;
                case DatabaseProviders.SqliteKey:
                    // BE-03 (auditoría 10.2): ALLOWLIST de sandbox (delta data-platform "solo
                    // dev/test"). Era denylist !Production: Staging y entornos desconocidos
                    // admitían Sqlite. El nombre resuelto es el autoritativo ya threadado
                    // (parámetro explícito > configuration > env vars); desconocido ⇒ fuera.
                    var environment = ResolveEnvironmentName(configuration, environmentName);
                    if (!SandboxEnvironments.IsSandbox(environment))
                    {
                        throw new InvalidOperationException(
                            "El proveedor 'Sqlite' solo está habilitado en entornos sandbox " +
                            $"(Development/Test); entorno actual: '{environment ?? "desconocido"}'. " +
                            "En Production use 'Postgres' o 'SqlServer' (delta data-platform).");
                    }

                    options.UseSqlite(connectionString);
                    break;
                default:
                    throw new InvalidOperationException($"Proveedor de base de datos no soportado: '{provider}'.");
            }

            options.AddInterceptors(new TenantWriteInterceptor(
                serviceProvider.GetRequiredService<ITenantContext>()));
        });

        // Spec 016/D2-D3 (T2): el commit explícito del caso de uso (Ticketing; reusable por los
        // demás contextos en specs sucesivas) sobre el MISMO DbContext scoped que ya comparten
        // los repos de la petición.
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();

        services.AddScoped<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
        return services;
    }

    /// <summary>
    /// Resuelve el nombre de entorno con el orden de autoridad usado por los gates: parámetro
    /// explícito (Api pasa <c>builder.Environment.EnvironmentName</c>, decisión 3.5), clave de
    /// configuración <c>environment</c> (sembrada por Generic Host) y variables
    /// <c>ASPNETCORE_ENVIRONMENT</c>/<c>DOTNET_ENVIRONMENT</c>. BE-03: quien consume el resultado
    /// decide con la ALLOWLIST (<see cref="SandboxEnvironments.IsSandbox"/>): nulo/desconocido ⇒
    /// NO sandbox (fail-closed), invirtiendo la antigua denylist "desconocido == no-Production".
    /// </summary>
    private static string? ResolveEnvironmentName(IConfiguration configuration, string? environmentName)
        => environmentName
           ?? configuration["environment"]
           ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
           ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");

    private static string RequireConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(DatabaseConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Falta la cadena de conexión '{DatabaseConnectionStringName}' (ConnectionStrings__Database).");
        }

        return connectionString;
    }

    private static IServiceCollection AddFixedfyFileStorage(this IServiceCollection services, IConfiguration configuration)
    {
        // Registro con fábrica diferida (misma razón que AddFixedfyDatabase): la configuración se
        // lee a la primera resolución de IFileStorage, cuando todas las fuentes —incluidas las de
        // los hosts de prueba— ya están aplicadas.
        // OCP (AGENTS.md §2): un proveedor nuevo = una clase nueva y una clave admitida aquí.
        services.AddSingleton<IFileStorage>(sp =>
        {
            var provider = RequireConfiguration(configuration, $"Storage:{ProviderKey}", "Storage__Provider");

            switch (Normalize(provider))
            {
                case StorageProviders.LocalKey:
                    var configuredPath = configuration[$"{LocalFileStorageOptions.SectionName}:Path"];
                    var options = Options.Create(new LocalFileStorageOptions
                    {
                        RootPath = string.IsNullOrWhiteSpace(configuredPath)
                            ? LocalFileStorageOptions.DefaultRootPath
                            : configuredPath,
                    });

                    return new LocalFileStorage(options, sp.GetRequiredService<ILogger<LocalFileStorage>>());
                default:
                    throw new InvalidOperationException($"Proveedor de almacenamiento no soportado: '{provider}'.");
            }
        });

        return services;
    }

    /// <summary>
    /// Cuotas (tarea 4.2, delta <c>quota-guard</c> + AGENTS.md §6): con <c>Billing:Enabled</c>
    /// ausente o false (defecto) resuelve <see cref="NoOpQuotaGuard"/>, que permite todo sin
    /// tablas ni proveedor; con true, la fábrica resuelve el proveedor por <c>Billing:Provider</c>
    /// (hoy solo <c>Mock</c> con límites en <c>Billing:Mock:*</c>). Un proveedor nuevo = una clase
    /// nueva + una clave admitida AQUÍ (OCP); ningún consumidor ramifica por nombre.
    /// </summary>
    /// <remarks>
    /// El gate de habilitación se evalúa en la FÁBRICA DIFERIDA (al primer uso de
    /// <see cref="IQuotaGuard"/>), no al registrar: es el mismo error de raíz que el fix del
    /// orquestador en base de datos/almacenamiento (tarea 3.4) — las fuentes inyectadas por
    /// <c>WebApplicationFactory</c> se aplican al Build, después de esta composición. Decidir
    /// «NoOp vs Mock» en el registro leería siempre el appsettings base y las pruebas (o un
    /// despliegue con env vars) no podrían activar el Mock. El fallo de configuración (proveedor
    /// desconocido, clave ausente con Billing activo, límite no numérico) se reporta en la
    /// resolución, nunca silenciosamente.
    /// <para>
    /// BE-04 (auditoría 10.2): <c>Mock</c> — doble de pruebas con contadores en memoria y límites
    /// inventables — queda RESTRINGIDO a entornos sandbox
    /// (<see cref="SandboxEnvironments.IsSandbox"/>): con <c>Billing:Enabled=true</c> fuera de
    /// Development/Test, resolver <see cref="IQuotaGuard"/> falla en caliente en lugar de dejar
    /// cuotas ficticias en un despliegue real. Un proveedor real (Manual/Stripe, spec 002) no se
    /// gatea: su seguridad no depende del nombre de entorno.
    /// </para>
    /// </remarks>
    private static IServiceCollection AddFixedfyBilling(
        this IServiceCollection services,
        IConfiguration configuration,
        string? environmentName)
    {
        services.TryAddSingleton<IQuotaGuard>(sp =>
        {
            var enabled = configuration[BillingConfiguration.EnabledKey];
            if (!string.Equals(enabled?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                // Defecto seguro (AGENTS §6): la plataforma opera sin Billing — sin tablas,
                // sin proveedor, sin configuración adicional.
                return new NoOpQuotaGuard();
            }

            var provider = RequireConfiguration(
                configuration,
                BillingConfiguration.ProviderKey,
                "Billing__Provider");

            // OCP: nuevo proveedor = nueva clase + nueva clave; sin `if provider==` fuera de aquí.
            switch (Normalize(provider))
            {
                case BillingProviders.MockKey:
                    // BE-04: el Mock solo vive en sandbox (fail-closed fuera del allowlist).
                    var environment = ResolveEnvironmentName(configuration, environmentName);
                    if (!SandboxEnvironments.IsSandbox(environment))
                    {
                        throw new InvalidOperationException(
                            "El proveedor de billing 'Mock' solo está habilitado en entornos sandbox " +
                            $"(Development/Test); entorno actual: '{environment ?? "desconocido"}'. " +
                            "En entornos reales use un proveedor de cuotas auténtico (spec 002).");
                    }

                    var options = new MockBillingOptions
                    {
                        MaxTicketsPerMonth = ReadInt32(
                            configuration, $"{MockBillingOptions.SectionName}:MaxTicketsPerMonth",
                            MockBillingOptions.DefaultMaxTicketsPerMonth),
                        MaxAttachmentBytes = ReadInt64(
                            configuration, $"{MockBillingOptions.SectionName}:MaxAttachmentBytes",
                            MockBillingOptions.DefaultMaxAttachmentBytes),
                    };

                    return new MockBillingProvider(options, sp.GetRequiredService<IDateTimeProvider>());
                default:
                    throw new InvalidOperationException($"Proveedor de billing no soportado: '{provider}'.");
            }
        });

        return services;
    }

    /// <summary>
    /// Composición de Identity (spec 002, tarea 2.6; ampliada con spec 004/BE-03): Argon2id,
    /// JWT RS256, rate limiter distribuido, repositorios EF, auditoría, criptografía 2FA
    /// (HKDF/AES-GCM/TOTP/Base32, BCL pura), lector de auditoría, almacén de retención y runner
    /// del job de fondo. Los puertos viven en <c>Fixedfy.Application.Identity</c>; aquí solo se
    /// cablean implementaciones.
    /// </summary>
    private static IServiceCollection AddFixedfyIdentity(
        this IServiceCollection services,
        IConfiguration configuration,
        string? environmentName)
    {
        services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.SectionName));
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.Configure<Argon2Options>(configuration.GetSection(Argon2Options.SectionName));

        // Spec 004 (BE-03): opciones del gate de 2FA y del job de retención, con VALIDACIÓN de
        // binding (H-11/D8: el flag solo alimenta el snapshot; Retention Days >= 1, US-8).
        services.AddOptions<TwoFactorOptions>()
            .Bind(configuration.GetSection(TwoFactorOptions.SectionName));
        services.AddOptions<RetentionOptions>()
            .Bind(configuration.GetSection(RetentionOptions.SectionName))
            .Validate(options => options.Days >= 1,
                "Retention:DeactivatedUsers:Days debe ser >= 1 (umbral estricto de retención, spec 004 US-8).");

        // Spec 004 (D5/H-02): clave maestra de protección de secretos y subclaves HKDF.
        // Validación fail-fast (IValidateOptions) con mensaje accionable; el host de Api (BE-04)
        // puede llamar .ValidateOnStart() para que el fallo sea de arranque (Infrastructure no
        // referencia Hosting.Abstractions — mismo patrón que el seed).
        services.AddOptions<TwoFactorKeyOptions>()
            .Bind(configuration.GetSection(TwoFactorKeyOptions.SectionName));
        // BE-A-03 (AUD-01): el validador recibe el nombre de entorno para rechazar fuera de
        // sandbox la clave SOLO-DEV petrificada en el repo (deny-list en el propio validador).
        services.AddSingleton<IValidateOptions<TwoFactorKeyOptions>>(
            new TwoFactorKeyOptionsValidator(environmentName));
        services.AddSingleton<TwoFactorKeyMaterial>();

        // BK-A01 (AUD-01, corrección de comentario): el registro es AddDistributedMemoryCache()
        // INCONDICIONAL — hoy NO existe ningún gancho de Redis ni de multi-instancia en código
        // (el comentario anterior decía "Redis en producción" como si ya estuviera resuelto).
        // El requisito de Redis para despliegue multi-instancia es de PLATAFORMA (F-03, design
        // §5) y está DEFERRED en security-triage.md (junto a BK-02/BK-06, PENDING_DYNAMIC_TEST):
        // hasta entonces, rate-limit y lockout son POR INSTANCIA y se documentan como deuda de
        // despliegue. Sin dependencias ni checks de arranque en esta ola.
        services.AddDistributedMemoryCache();

        services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
        services.AddSingleton<IJwtTokenGenerator>(sp => new JwtTokenGenerator(
            sp.GetRequiredService<IOptions<JwtOptions>>(),
            sp.GetRequiredService<IOptions<AuthOptions>>(),
            environmentName));
        services.AddSingleton<IRateLimiter, MemoryRateLimiter>();

        // Spec 004 (BE-03): criptografía de 2FA y material de challenge — todos los puertos que
        // los handlers de BE-02 consumen con PortGuards quedan REGISTRADOS (el guard deja de
        // saltar y permanece como red de seguridad). BCL pura (AGENTS §9): HKDF Extract+Expand,
        // AES-256-GCM, RFC 6238, Base32 y HMAC con System.Security.Cryptography.
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
        services.AddSingleton<ITotpVerifier, Rfc6238TotpVerifier>();
        services.AddSingleton<ITotpSecretGenerator, TotpSecretGenerator>();
        services.AddSingleton<IRecoveryCodeGenerator, RecoveryCodeGenerator>();
        services.AddSingleton<IChallengeTokenGenerator, ChallengeTokenGenerator>();

        services.AddScoped<IUserRepository, EfUserRepository>();
        services.AddScoped<IRefreshTokenStore, EfRefreshTokenStore>();
        services.AddScoped<IMembershipResolver, DefaultMembershipResolver>();
        services.AddScoped<IAuditLogger, EfAuditLogger>();

        // Spec 003 (T3, adelanto mínimo de T4 exigido por la composición): los handlers de
        // tenancy registrados por MediatR requieren sus puertos resueltos. La configuración EF de
        // Organization/Membership (T2) ya existe; las piezas restantes de T4 (migración de
        // consumidores, claim tenant_slug, rate-limits de Api) no se tocan aquí.
        services.AddScoped<IOrganizationRepository, EfOrganizationRepository>();
        services.AddScoped<IMembershipPermissionsResolver, EfMembershipPermissionsResolver>();

        // Spec 004 (BE-03, H-16): lector del trail de auditoría propio (export US-6) y lecturas
        // de plataforma de retención (job US-8 + DELETE /me US-7, exención H1 con test guardián).
        services.AddScoped<IAuditLogReader, EfAuditLogReader>();
        services.AddScoped<IRetentionCandidateStore, RetentionCandidateStore>();

        // Spec 004 (BE-03, H-10): runner PURO del job de retención. El adaptador IHostedService
        // y su wiring en el host (hostlifetime, entorno) son de BE-04 (mismo patrón que
        // DevSeedRunner/DevSeedHostedService): resuélvalo como singleton y móntelo en el host.
        services.AddSingleton<RetentionAnonymizationJobRunner>();

        return services;
    }

    /// <summary>
    /// Persistencia de la taxonomía (spec 005, tarea T3): repos de los agregados
    /// <c>Category</c>/<c>Priority</c> y el auditor del puerto propio de Ticketing. Scoped como
    /// los demás repos: comparten el <c>DbContext</c> de la petición, de modo que el conteo del
    /// límite, el staging y el <c>SaveChangesAsync</c> final de cada caso de uso van en UNA
    /// transacción (boundary transaccional H3). Sin configuración: la taxonomía no tiene
    /// proveedores ni opciones (D2/D3).
    /// </summary>
    private static IServiceCollection AddFixedfyTaxonomy(this IServiceCollection services)
    {
        services.AddScoped<ICategoryRepository, EfCategoryRepository>();
        services.AddScoped<IPriorityRepository, EfPriorityRepository>();
        services.AddScoped<ITaxonomyAuditLogger, EfTaxonomyAuditLogger>();
        return services;
    }

    /// <summary>
    /// Persistencia del ticketing de incidencias (specs 006 y 007, tareas T3): repositorio del
    /// agregado <c>Incident</c> (con la conversación de la raíz), contador ATÓMICO de
    /// referencias, guardia de estado de la transición, contador ATÓMICO del round-robin de
    /// asignación, resolvedor del pool de Agents, lecturas de rol/permiso (REUSA el resolver de
    /// 003), lector de timeline (proyección del AuditLog), directorio de usuarios y
    /// enriquecedor de lectura (proyecciones por join), y el auditor del puerto propio de
    /// Ticketing. Scoped como los demás servicios de persistencia: comparten el
    /// <c>DbContext</c> de la petición, de modo que los consumos de contador, el staging del
    /// agregado y el commit único del caso de uso van en UNA transacción (boundary
    /// transaccional documentado en <c>EfReferenceCounter</c>/<c>EfAssignmentCounter</c>/
    /// <c>EfIncidentRepository</c>). Sin configuración: las incidencias no tienen proveedores
    /// ni opciones.
    /// </summary>
    private static IServiceCollection AddFixedfyTicketingIncidents(this IServiceCollection services)
    {
        services.AddScoped<IIncidentRepository, EfIncidentRepository>();
        services.AddScoped<IReferenceCounter, EfReferenceCounter>();
        services.AddScoped<IUserDirectory, EfUserDirectory>();
        services.AddScoped<IIncidentReadEnricher, EfIncidentReadEnricher>();
        services.AddScoped<IIncidentAuditLogger, EfIncidentAuditLogger>();
        services.AddScoped<IAttachmentReader, EfAttachmentReader>(); // spec 008 (T3): lookup D5

        // Spec 007 (T3): puertos del ciclo de vida — el orquestador ya ratificó que los 361
        // fails de Api.Tests son por DI pendiente de estos registros (patrón de 006).
        services.AddScoped<IIncidentStatusGuard, EfIncidentStatusGuard>();   // US-1: UPDATE condicional
        // Spec 017 (BE-INTEG-01): guardia de asignación — el MISMO patrón condicional del status
        // guard aplicado a la carrera de asignaciones paralelas (arbitraje real en BD).
        services.AddScoped<IIncidentAssigneeGuard, EfIncidentAssigneeGuard>(); // US-2: WHERE AssignedTo IS NULL
        services.AddScoped<IAgentPoolResolver, EfAgentPoolResolver>();       // US-2: pool D3
        services.AddScoped<IAssignmentCounter, EfAssignmentCounter>();       // US-2: round-robin D3
        services.AddScoped<ITenantRoleReader, EfTenantRoleReader>();         // US-1: matriz D2
        services.AddScoped<ITenantPermissionReader, EfTenantPermissionReader>(); // US-2/US-3: D9
        services.AddScoped<IIncidentTimelineReader, EfIncidentTimelineReader>(); // US-4: proyección D4

        // Spec 008 (T4 — defecto de composición destapado por los primeros tests de Api):
        // el handler de subida (T2) consume IFileContentValidator (allowlist D3 + magic bytes
        // fail-closed) y NADIE lo registraba: cualquier host REAL fallaba al construir el
        // IRequestHandler (los tests de Application lo construyen a mano y no ejercitan DI).
        // Servicio PURO y sin estado (solo lee el stream que le entrega la petición) → Singleton.
        services.TryAddSingleton<IFileContentValidator, FileContentValidator>();

        return services;
    }

    /// <summary>
    /// Canal de notificaciones (spec 009, tarea T2): repositorio del agregado
    /// <c>Notification</c>, lookup de participantes de la incidencia (contrato con Ticketing),
    /// envío SMTP del puerto transversal <c>IEmailSender</c> (credenciales/remitente SOLO de
    /// configuración, sección <c>Smtp</c>) y el runner del job de entrega de email. Los handlers
    /// de eventos de Application.Notification los escanea MediatR en el composition root de Api
    /// (MessagingSetup, T3). El adaptador <c>IHostedService</c> con el bucle
    /// <c>PeriodicTimer</c> (~30 s) que invoca <c>EmailNotificationDeliveryRunner.ExecuteOnceAsync</c>
    /// también es de T3 (patrón <c>DevSeedRunner</c>/<c>RetentionAnonymizationJobRunner</c>).
    /// </summary>
    /// <remarks>
    /// El runner es SINGLETON sin estado por tick: resuelve <c>DbContextOptions</c>/repo de un
    /// SCOPE NUEVO por tick (el job no vive dentro de una petición HTTP; jamás captura servicios
    /// scoped como dependencia de constructor) y abre un contexto POR FILA con el tenant de la
    /// fila (filtro global + <c>TenantWriteInterceptor</c> intactos — ver doc de la clase).
    /// </remarks>
    private static IServiceCollection AddFixedfyNotification(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SmtpOptions>().Bind(configuration.GetSection(SmtpOptions.SectionName));
        services.AddOptions<EmailDeliveryOptions>().Bind(configuration.GetSection(EmailDeliveryOptions.SectionName));

        services.AddScoped<INotificationRepository, EfNotificationRepository>();
        services.AddScoped<IIncidentParticipantsLookup, EfIncidentParticipantsLookup>();

        services.AddSingleton<Fixedfy.Application.Ports.IEmailSender, SmtpEmailSender>();
        services.AddSingleton<EmailNotificationTemplateRenderer>();
        services.AddSingleton<EmailNotificationDeliveryRunner>();

        return services;
    }

    private static int ReadInt32(IConfiguration configuration, string key, int defaultValue)
    {
        var raw = configuration[key];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        return int.TryParse(raw, NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"La configuración '{key}' debe ser un entero: '{raw}'.");
    }

    private static long ReadInt64(IConfiguration configuration, string key, long defaultValue)
    {
        var raw = configuration[key];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        return long.TryParse(raw, NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"La configuración '{key}' debe ser un entero: '{raw}'.");
    }

    private static string RequireConfiguration(IConfiguration configuration, string key, string environmentName)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Falta la configuración obligatoria '{key}' ({environmentName}).");
        }

        return value;
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();
}