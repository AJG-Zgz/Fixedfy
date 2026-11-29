using Fixedfy.Application.Ports;
using Fixedfy.Application.Storage;
using Fixedfy.Infrastructure.Clock;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
    /// Alcance de la tarea 2.x: lo mínimo para los readiness checks. Modelo de entidades,
    /// <c>IEntityTypeConfiguration</c>, factoría design-time, convención de filtro por
    /// <c>OrganizationId</c> y soporte SQLite dev-only corresponden a la tarea 3.4
    /// (database-implementer).
    /// </remarks>
    public static IServiceCollection AddFixedfyInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddFixedfyClock();
        services.AddFixedfyDatabase(configuration);
        services.AddFixedfyFileStorage(configuration);
        return services;
    }

    /// <summary>
    /// Reloj único de la aplicación (tarea 3.2): singleton sin estado sobre el UTC del sistema.
    /// Application define el contrato (<c>IDateTimeProvider</c>) y aquí solo se cablea la
    /// implementación; los tests inyectan su propio reloj congelado (spec delta data-platform).
    /// </summary>
    private static IServiceCollection AddFixedfyClock(this IServiceCollection services)
    {
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        return services;
    }

    private static IServiceCollection AddFixedfyDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        // Lectura DIFERIDA dentro de la acción de opciones: así ven tanto appsettings como las
        // fuentes inyectadas por WebApplicationFactory (que se aplican al Build, no antes —
        // causa raíz del fallo en hosts de prueba). La configuración inválida se reporta en el
        // primer uso (DbContext/health check degradado), no en el arranque.
        services.AddDbContext<FixedfyDbContext>(options =>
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
                default:
                    throw new InvalidOperationException($"Proveedor de base de datos no soportado: '{provider}'.");
            }
        });

        services.AddScoped<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
        return services;
    }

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
