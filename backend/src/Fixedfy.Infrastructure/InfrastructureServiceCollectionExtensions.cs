using Fixedfy.Application.Ports;
using Fixedfy.Application.Storage;
using Fixedfy.Infrastructure.Persistence;
using Fixedfy.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

        services.AddFixedfyDatabase(configuration);
        services.AddFixedfyFileStorage(configuration);
        return services;
    }

    private static IServiceCollection AddFixedfyDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(DatabaseConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Falta la cadena de conexión '{DatabaseConnectionStringName}' (ConnectionStrings__Database).");
        }

        var provider = RequireConfiguration(configuration, $"Database:{ProviderKey}", "Database__Provider");

        services.AddDbContext<FixedfyDbContext>(options =>
        {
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

    private static IServiceCollection AddFixedfyFileStorage(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = RequireConfiguration(configuration, $"Storage:{ProviderKey}", "Storage__Provider");
        var configuredPath = configuration[$"{LocalFileStorageOptions.SectionName}:Path"];

        var options = new LocalFileStorageOptions
        {
            RootPath = string.IsNullOrWhiteSpace(configuredPath)
                ? LocalFileStorageOptions.DefaultRootPath
                : configuredPath,
        };

        // OCP (AGENTS.md §2): un proveedor nuevo = una clase nueva y una clave admitida aquí.
        switch (Normalize(provider))
        {
            case StorageProviders.LocalKey:
                services.AddSingleton(Options.Create(options));
                services.AddSingleton<IFileStorage, LocalFileStorage>();
                break;
            default:
                throw new InvalidOperationException($"Proveedor de almacenamiento no soportado: '{provider}'.");
        }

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
